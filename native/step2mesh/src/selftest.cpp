#include "selftest.h"

#include "mesh_format.h"

// windows.h は OCCT のヘッダーより先に読む（Standard_Macro.hxx が NONLS を定義するので、後だと WideCharToMultiByte が宣言されない）。
#include <windows.h>

#include <BRepAlgoAPI_Cut.hxx>
#include <BRepPrimAPI_MakeBox.hxx>
#include <BRepPrimAPI_MakeCylinder.hxx>
#include <IGESCAFControl_Writer.hxx>
#include <Interface_Static.hxx>
#include <Quantity_Color.hxx>
#include <STEPCAFControl_Writer.hxx>
#include <STEPControl_StepModelType.hxx>
#include <TDataStd_Name.hxx>
#include <TDocStd_Document.hxx>
#include <UnitsMethods_LengthUnit.hxx>
#include <XCAFApp_Application.hxx>
#include <XCAFDoc_ColorTool.hxx>
#include <XCAFDoc_DocumentTool.hxx>
#include <XCAFDoc_ShapeTool.hxx>
#include <gp_Ax2.hxx>
#include <gp_Trsf.hxx>


#include <cfloat>
#include <cmath>
#include <cstdio>
#include <vector>

namespace fdmesh
{

namespace
{

std::string narrow(const std::wstring& w)
{
  const int n = WideCharToMultiByte(CP_UTF8, 0, w.c_str(), (int)w.size(), nullptr, 0, nullptr, nullptr);
  std::string s(n, '\0');
  WideCharToMultiByte(CP_UTF8, 0, w.c_str(), (int)w.size(), s.data(), n, nullptr, nullptr);
  return s;
}

TopLoc_Location translation(double x, double y, double z)
{
  gp_Trsf t;
  t.SetTranslation(gp_Vec(x, y, z));
  return TopLoc_Location(t);
}

// 箱（赤）・円筒 2 つ（緑、片方はインスタンスに青）・穴の開いた板（色なし）の組立。
Handle(TDocStd_Document) buildDocument()
{
  Handle(XCAFApp_Application) app = XCAFApp_Application::GetApplication();
  Handle(TDocStd_Document) doc;
  app->NewDocument("MDTV-XCAF", doc);
  XCAFDoc_DocumentTool::SetLengthUnit(doc, 1.0, UnitsMethods_LengthUnit_Millimeter);
  Handle(XCAFDoc_ShapeTool) shapes = XCAFDoc_DocumentTool::ShapeTool(doc->Main());
  Handle(XCAFDoc_ColorTool) colors = XCAFDoc_DocumentTool::ColorTool(doc->Main());

  const TopoDS_Shape box = BRepPrimAPI_MakeBox(20.0, 10.0, 5.0).Shape();
  const TopoDS_Shape cylinder = BRepPrimAPI_MakeCylinder(5.0, 15.0).Shape();
  const TopoDS_Shape plateBlank = BRepPrimAPI_MakeBox(30.0, 30.0, 2.0).Shape();
  const TopoDS_Shape hole = BRepPrimAPI_MakeCylinder(gp_Ax2(gp_Pnt(15.0, 15.0, -1.0), gp::DZ()), 6.0, 4.0).Shape();
  const TopoDS_Shape plate = BRepAlgoAPI_Cut(plateBlank, hole).Shape();

  const TDF_Label boxLabel = shapes->AddShape(box, false);
  const TDF_Label cylLabel = shapes->AddShape(cylinder, false);
  const TDF_Label plateLabel = shapes->AddShape(plate, false);
  TDataStd_Name::Set(boxLabel, "box");
  TDataStd_Name::Set(cylLabel, "cylinder");
  TDataStd_Name::Set(plateLabel, "plate");
  colors->SetColor(boxLabel, Quantity_Color(1.0, 0.0, 0.0, Quantity_TOC_sRGB), XCAFDoc_ColorSurf);
  colors->SetColor(cylLabel, Quantity_Color(0.0, 1.0, 0.0, Quantity_TOC_sRGB), XCAFDoc_ColorSurf);

  const TDF_Label assembly = shapes->NewShape();
  TDataStd_Name::Set(assembly, "selftest-assembly");
  TDataStd_Name::Set(shapes->AddComponent(assembly, boxLabel, TopLoc_Location()), "box:1");
  TDataStd_Name::Set(shapes->AddComponent(assembly, cylLabel, translation(40.0, 0.0, 0.0)), "cylinder:1");
  const TDF_Label cyl2 = shapes->AddComponent(assembly, cylLabel, translation(60.0, 0.0, 0.0));
  TDataStd_Name::Set(cyl2, "cylinder:2");
  // インスタンスだけに付けた色。IGES では青になるが、OCCT 8.0.1 の STEP の書き出し→読み込みでは
  // 青が残らず部品の緑になる（書き出された OVER_RIDING_STYLED_ITEM を読み込み側が当てない）。
  colors->SetColor(cyl2, Quantity_Color(0.0, 0.0, 1.0, Quantity_TOC_sRGB), XCAFDoc_ColorSurf);
  TDataStd_Name::Set(shapes->AddComponent(assembly, plateLabel, translation(0.0, -50.0, 0.0)), "plate:1");
  shapes->UpdateAssemblies();
  return doc;
}

struct Stats
{
  size_t parts = 0;
  size_t triangles = 0;
  size_t colored = 0;
  size_t uncolored = 0;
  double minX = DBL_MAX, minY = DBL_MAX, minZ = DBL_MAX;
  double maxX = -DBL_MAX, maxY = -DBL_MAX, maxZ = -DBL_MAX;
  double signedVolume = 0.0;    // 外向きの巻きなら正
  size_t normalsAgainst = 0;    // 頂点法線が三角形の向きと逆の三角形
};

Stats measure(const std::vector<Part>& parts)
{
  Stats s;
  s.parts = parts.size();
  for (const Part& p : parts)
  {
    (p.rgba[3] < 0.0f ? s.uncolored : s.colored)++;
    s.triangles += p.indices.size() / 3;
    const float* pos = p.positions.data();
    const float* nrm = p.normals.data();
    for (size_t v = 0; v < p.positions.size(); v += 3)
    {
      s.minX = std::min(s.minX, (double)pos[v]);
      s.minY = std::min(s.minY, (double)pos[v + 1]);
      s.minZ = std::min(s.minZ, (double)pos[v + 2]);
      s.maxX = std::max(s.maxX, (double)pos[v]);
      s.maxY = std::max(s.maxY, (double)pos[v + 1]);
      s.maxZ = std::max(s.maxZ, (double)pos[v + 2]);
    }
    for (size_t k = 0; k < p.indices.size(); k += 3)
    {
      const float* a = pos + p.indices[k] * 3;
      const float* b = pos + p.indices[k + 1] * 3;
      const float* c = pos + p.indices[k + 2] * 3;
      const double cx = (double)b[1] * c[2] - (double)b[2] * c[1];
      const double cy = (double)b[2] * c[0] - (double)b[0] * c[2];
      const double cz = (double)b[0] * c[1] - (double)b[1] * c[0];
      s.signedVolume += (a[0] * cx + a[1] * cy + a[2] * cz) / 6.0;

      const double ux = b[0] - a[0], uy = b[1] - a[1], uz = b[2] - a[2];
      const double wx = c[0] - a[0], wy = c[1] - a[1], wz = c[2] - a[2];
      const double fx = uy * wz - uz * wy, fy = uz * wx - ux * wz, fz = ux * wy - uy * wx;
      const float* na = nrm + p.indices[k] * 3;
      const float* nb = nrm + p.indices[k + 1] * 3;
      const float* nc = nrm + p.indices[k + 2] * 3;
      const double dot = fx * (na[0] + nb[0] + nc[0]) + fy * (na[1] + nb[1] + nc[1]) + fz * (na[2] + nb[2] + nc[2]);
      if (dot < 0.0)
        s.normalsAgainst++;
    }
  }
  return s;
}

bool nearlyEqual(double a, double b, double tol)
{
  return std::fabs(a - b) <= tol;
}

int check(const char* label, ConvertFn convert, const std::wstring& input, const std::wstring& output, size_t expectParts,
          size_t expectColored, size_t expectUncolored, bool checkVolume)
{
  const int rc = convert(input, output, 0.001, 0.35);
  if (rc != 0)
  {
    std::fprintf(stderr, "selftest %s: FAIL convert rc=%d\n", label, rc);
    return 1;
  }
  std::vector<Part> parts;
  std::string err;
  if (!readFdmesh(output, parts, err))
  {
    std::fprintf(stderr, "selftest %s: FAIL read back: %s\n", label, err.c_str());
    return 1;
  }
  const Stats s = measure(parts);
  // 体積: 箱 1000 + 円筒 2×π×25×15 + 板 1800 − π×36×2
  const double expectVolume = 1000.0 + 2.0 * M_PI * 25.0 * 15.0 + 1800.0 - M_PI * 36.0 * 2.0;
  std::fprintf(stderr,
               "selftest %s: parts=%zu colored=%zu uncolored=%zu triangles=%zu bbox=(%.3f %.3f %.3f)-(%.3f %.3f %.3f) "
               "volume=%.1f (expect %.1f) normalsAgainst=%zu\n",
               label, s.parts, s.colored, s.uncolored, s.triangles, s.minX, s.minY, s.minZ, s.maxX, s.maxY, s.maxZ,
               s.signedVolume, expectVolume, s.normalsAgainst);

  bool ok = true;
  if (expectParts != 0 && s.parts != expectParts)
    ok = false;
  if (s.colored != expectColored || s.uncolored != expectUncolored)
    ok = false;
  const double tol = 0.05;
  if (!nearlyEqual(s.minX, 0.0, tol) || !nearlyEqual(s.maxX, 65.0, tol) || !nearlyEqual(s.minY, -50.0, tol) || !nearlyEqual(s.maxY, 10.0, tol) ||
      !nearlyEqual(s.minZ, 0.0, tol) || !nearlyEqual(s.maxZ, 15.0, tol))
    ok = false;
  if (checkVolume && std::fabs(s.signedVolume - expectVolume) > expectVolume * 0.01)
    ok = false;
  if (s.normalsAgainst != 0)
    ok = false;
  std::fprintf(stderr, "selftest %s: %s\n", label, ok ? "PASS" : "FAIL");
  return ok ? 0 : 1;
}

} // namespace

int runSelftest(const std::wstring& outDir, ConvertFn convert)
{
  CreateDirectoryW(outDir.c_str(), nullptr);
  const std::wstring dir = outDir + L"\\";
  Handle(TDocStd_Document) doc = buildDocument();

  const std::wstring stepMm = dir + L"selftest_mm.step";
  const std::wstring stepM = dir + L"selftest_m.step";
  const std::wstring iges = dir + L"selftest.igs";
  const std::wstring igesBrep = dir + L"selftest_brep.igs";
  {
    STEPCAFControl_Writer writer;
    if (!writer.Transfer(doc, STEPControl_AsIs) || writer.Write(narrow(stepMm).c_str()) != IFSelect_RetDone)
    {
      std::fprintf(stderr, "selftest: FAIL write %s\n", narrow(stepMm).c_str());
      return 1;
    }
  }
  {
    // 単位の換算を試すため、メートルで書いた STEP も作る。
    Interface_Static::SetCVal("write.step.unit", "M");
    STEPCAFControl_Writer writer;
    const bool ok = writer.Transfer(doc, STEPControl_AsIs) && writer.Write(narrow(stepM).c_str()) == IFSelect_RetDone;
    Interface_Static::SetCVal("write.step.unit", "MM");
    if (!ok)
    {
      std::fprintf(stderr, "selftest: FAIL write %s\n", narrow(stepM).c_str());
      return 1;
    }
  }
  {
    IGESCAFControl_Writer writer;
    if (!writer.Transfer(doc) || !writer.Write(narrow(iges).c_str()))
    {
      std::fprintf(stderr, "selftest: FAIL write %s\n", narrow(iges).c_str());
      return 1;
    }
  }
  {
    // 面ごと（既定）ではなく、ソリッド（MSBO）で書いた IGES も作る。
    Interface_Static::SetIVal("write.iges.brep.mode", 1);
    IGESCAFControl_Writer writer;
    const bool ok = writer.Transfer(doc) && writer.Write(narrow(igesBrep).c_str());
    Interface_Static::SetIVal("write.iges.brep.mode", 0);
    if (!ok)
    {
      std::fprintf(stderr, "selftest: FAIL write %s\n", narrow(igesBrep).c_str());
      return 1;
    }
  }

  int failures = 0;
  // 部品 4 つ（箱・円筒・青の円筒・板）。色付き 3、色なし 1。
  failures += check("step-mm", convert, stepMm, dir + L"selftest_mm.fdmesh", 4, 3, 1, true);
  failures += check("step-m", convert, stepM, dir + L"selftest_m.fdmesh", 4, 3, 1, true);
  // IGES は組立を持たないので part の数は問わない。色の数だけ見る。
  // 面ごとの IGES（トリム曲面）は面の表裏を持たないので、体積（巻きの向き）は見ない。
  failures += check("iges", convert, iges, dir + L"selftest_igs.fdmesh", 0, 3, 1, false);
  failures += check("iges-brep", convert, igesBrep, dir + L"selftest_brep_igs.fdmesh", 0, 3, 1, true);
  std::fprintf(stderr, "selftest: %s\n", failures == 0 ? "ALL PASS" : "FAILED");
  return failures == 0 ? 0 : 1;
}

} // namespace fdmesh
