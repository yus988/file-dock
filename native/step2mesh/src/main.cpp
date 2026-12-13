// fd-step2mesh: STEP / IGES を三角形メッシュ（FDMESH 形式）へ変換する。
// FileDock の 3D プレビュー用。表示は C# 側で行い、ここは変換だけを受け持つ。
// 形式は README.md を参照。

// windows.h は OCCT のヘッダーより先に読む（Standard_Macro.hxx が NONLS を定義するので、後だと WideCharToMultiByte が宣言されない）。
#include <windows.h>

#include <BRepBndLib.hxx>
#include <BRepMesh_IncrementalMesh.hxx>
#include <BRep_Builder.hxx>
#include <Bnd_Box.hxx>
#include <IGESCAFControl_Reader.hxx>
#include <IMeshTools_Parameters.hxx>
#include <Message.hxx>
#include <Message_Messenger.hxx>
#include <OSD.hxx>
#include <Quantity_ColorRGBA.hxx>
#include <RWMesh_FaceIterator.hxx>
#include <STEPCAFControl_Reader.hxx>
#include <Standard_Failure.hxx>
#include <NCollection_Sequence.hxx>
#include <TDataStd_Name.hxx>
#include <TDF_Label.hxx>
#include <TDocStd_Document.hxx>
#include <TopoDS_Compound.hxx>
#include <UnitsMethods_LengthUnit.hxx>
#include <XCAFApp_Application.hxx>
#include <XCAFDoc_DocumentTool.hxx>
#include <XCAFDoc_ShapeTool.hxx>
#include <XCAFPrs_DocumentExplorer.hxx>


#include <chrono>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <map>
#include <string>
#include <vector>

#include "mesh_format.h"
#include "selftest.h"

namespace
{

enum ExitCode
{
  Exit_Ok = 0,
  Exit_Args = 1,
  Exit_Read = 2,
  Exit_Empty = 3,
  Exit_Write = 4,
};

void progress(const char* stage)
{
  std::fprintf(stderr, "progress: %s\n", stage);
  std::fflush(stderr);
}

std::string toUtf8(const std::wstring& w)
{
  if (w.empty())
    return std::string();
  const int n = WideCharToMultiByte(CP_UTF8, 0, w.c_str(), (int)w.size(), nullptr, 0, nullptr, nullptr);
  std::string s(n, '\0');
  WideCharToMultiByte(CP_UTF8, 0, w.c_str(), (int)w.size(), s.data(), n, nullptr, nullptr);
  return s;
}

std::wstring lowerExt(const std::wstring& path)
{
  const size_t dot = path.find_last_of(L'.');
  if (dot == std::wstring::npos)
    return std::wstring();
  std::wstring e = path.substr(dot);
  for (auto& c : e)
    c = (wchar_t)towlower(c);
  return e;
}

std::string labelName(const TDF_Label& label)
{
  Handle(TDataStd_Name) attr;
  if (!label.IsNull() && label.FindAttribute(TDataStd_Name::GetID(), attr))
  {
    const TCollection_ExtendedString& ext = attr->Get();
    std::wstring w;
    w.reserve(ext.Length());
    for (int i = 1; i <= ext.Length(); ++i)
      w.push_back((wchar_t)ext.Value(i));
    return toUtf8(w);
  }
  return std::string();
}

// 一時ファイルの名前を本来の名前へ置き換える。
bool replaceFile(const std::wstring& tmp, const std::wstring& dst)
{
  return MoveFileExW(tmp.c_str(), dst.c_str(), MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH) != 0;
}

} // namespace

namespace fdmesh
{

int readDocument(const std::wstring& input, Handle(TDocStd_Document)& doc)
{
  Handle(XCAFApp_Application) app = XCAFApp_Application::GetApplication();
  app->NewDocument("MDTV-XCAF", doc);
  // 文書の長さの単位を mm にする（読み込み時に mm へ換算される）。
  XCAFDoc_DocumentTool::SetLengthUnit(doc, 1.0, UnitsMethods_LengthUnit_Millimeter);

  const std::string path = toUtf8(input);
  const std::wstring ext = lowerExt(input);
  if (ext == L".step" || ext == L".stp")
  {
    STEPCAFControl_Reader reader;
    reader.SetColorMode(true);
    reader.SetNameMode(true);
    reader.SetLayerMode(false);
    reader.SetPropsMode(false);
    reader.SetGDTMode(false);
    reader.SetMatMode(false);
    reader.SetViewMode(false);
    if (reader.ReadFile(path.c_str()) != IFSelect_RetDone)
      return Exit_Read;
    progress("transfer");
    if (!reader.Transfer(doc))
      return Exit_Read;
  }
  else if (ext == L".iges" || ext == L".igs")
  {
    IGESCAFControl_Reader reader;
    reader.SetColorMode(true);
    reader.SetNameMode(true);
    reader.SetLayerMode(false);
    if (reader.ReadFile(path.c_str()) != IFSelect_RetDone)
      return Exit_Read;
    progress("transfer");
    if (!reader.Transfer(doc))
      return Exit_Read;
  }
  else
  {
    return Exit_Read;
  }
  return Exit_Ok;
}

void meshDocument(const Handle(TDocStd_Document)& doc, double relDeflection, double angle)
{
  Handle(XCAFDoc_ShapeTool) shapeTool = XCAFDoc_DocumentTool::ShapeTool(doc->Main());
  NCollection_Sequence<TDF_Label> roots;
  shapeTool->GetFreeShapes(roots);

  TopoDS_Compound all;
  BRep_Builder builder;
  builder.MakeCompound(all);
  for (NCollection_Sequence<TDF_Label>::Iterator it(roots); it.More(); it.Next())
  {
    const TopoDS_Shape s = XCAFDoc_ShapeTool::GetShape(it.Value());
    if (!s.IsNull())
      builder.Add(all, s);
  }

  Bnd_Box box;
  BRepBndLib::Add(all, box);
  double diag = 1.0;
  if (!box.IsVoid())
    diag = std::sqrt(box.SquareExtent());
  if (!(diag > 0.0))
    diag = 1.0;

  IMeshTools_Parameters params;
  params.Deflection = relDeflection * diag;
  params.Angle = angle;
  params.Relative = false;
  params.InParallel = true;
  params.CleanModel = true;
  BRepMesh_IncrementalMesh mesher(all, params);
}

// 部品（XCAF のインスタンス）ごと・色ごとに面をまとめて part にする。
std::vector<Part> collectParts(const Handle(TDocStd_Document)& doc)
{
  std::vector<Part> parts;
  XCAFPrs_DocumentExplorer explorer(doc, XCAFPrs_DocumentExplorerFlags_None);
  for (; explorer.More(); explorer.Next())
  {
    const XCAFPrs_DocumentNode& node = explorer.Current();
    if (node.IsAssembly)
      continue;

    // インスタンスの名前を先に使う。ただし OCCT が自動で付ける "=>[0:1:1:5]" の形は意味が無いので、部品の名前を使う
    std::string name = labelName(node.Label);
    if (name.empty() || name.rfind("=>[", 0) == 0)
      name = labelName(node.RefLabel);

    // 色の印（a < 0 は色なし）をキーに、この部品の面をまとめる。
    std::map<std::array<float, 4>, size_t> byColor;
    for (RWMesh_FaceIterator face(node.RefLabel, node.Location, true, node.Style); face.More(); face.Next())
    {
      if (face.IsEmptyMesh())
        continue;

      std::array<float, 4> rgba = {0.0f, 0.0f, 0.0f, -1.0f};
      if (face.HasFaceColor())
      {
        const Quantity_ColorRGBA& c = face.FaceColor();
        // Quantity_Color の値は線形 RGB。表示側は sRGB を想定するので sRGB に直す。
        double r, g, b;
        c.GetRGB().Values(r, g, b, Quantity_TOC_sRGB);
        rgba = {(float)r, (float)g, (float)b, c.Alpha()};
      }

      auto found = byColor.find(rgba);
      size_t index;
      if (found == byColor.end())
      {
        index = parts.size();
        byColor.emplace(rgba, index);
        Part p;
        p.name = name;
        p.rgba = rgba;
        parts.push_back(std::move(p));
      }
      else
      {
        index = found->second;
      }
      appendFace(parts[index], face);
    }
  }
  return parts;
}

} // namespace fdmesh

namespace
{

void usage()
{
  std::fprintf(stderr,
               "usage: fd-step2mesh <input.step|stp|iges|igs> <output.fdmesh> [--deflection <rel>] [--angle <rad>]\n"
               "       fd-step2mesh --selftest <outdir>\n");
}

int convert(const std::wstring& input, const std::wstring& output, double relDeflection, double angle)
{
  const auto t0 = std::chrono::steady_clock::now();
  progress("read");
  Handle(TDocStd_Document) doc;
  int rc = fdmesh::readDocument(input, doc);
  if (rc != Exit_Ok)
  {
    std::fprintf(stderr, "error: cannot read input\n");
    return rc;
  }

  progress("mesh");
  fdmesh::meshDocument(doc, relDeflection, angle);

  progress("collect");
  std::vector<fdmesh::Part> parts = fdmesh::collectParts(doc);
  uint64_t triangles = 0;
  for (const auto& p : parts)
    triangles += p.indices.size() / 3;
  if (triangles == 0)
  {
    std::fprintf(stderr, "error: no triangles\n");
    return Exit_Empty;
  }

  progress("write");
  const std::wstring tmp = output + L".tmp" + std::to_wstring(GetCurrentProcessId());
  if (!fdmesh::writeFdmesh(tmp, parts) || !replaceFile(tmp, output))
  {
    DeleteFileW(tmp.c_str());
    std::fprintf(stderr, "error: cannot write output\n");
    return Exit_Write;
  }

  const auto ms = std::chrono::duration_cast<std::chrono::milliseconds>(std::chrono::steady_clock::now() - t0).count();
  std::fprintf(stderr, "done: parts=%zu triangles=%llu ms=%lld\n", parts.size(), (unsigned long long)triangles,
               (long long)ms);
  return Exit_Ok;
}

bool parseDouble(const wchar_t* s, double& out)
{
  wchar_t* end = nullptr;
  const double v = std::wcstod(s, &end);
  if (end == s || *end != L'\0' || !std::isfinite(v) || v <= 0.0)
    return false;
  out = v;
  return true;
}

} // namespace

int wmain(int argc, wchar_t** argv)
{
  // OCCT のメッセージ（標準出力）は使わない。進み具合は標準エラーに自前で出す。
  Message::DefaultMessenger()->ChangePrinters().Clear();
  OSD::SetSignal(false);

  if (argc == 3 && std::wcscmp(argv[1], L"--selftest") == 0)
  {
    try
    {
      return fdmesh::runSelftest(argv[2], &convert);
    }
    catch (const Standard_Failure& e)
    {
      std::fprintf(stderr, "error: %s\n", e.what());
      return Exit_Read;
    }
  }

  std::vector<std::wstring> positional;
  double relDeflection = 0.001;
  double angle = 0.35;
  for (int i = 1; i < argc; ++i)
  {
    if (std::wcscmp(argv[i], L"--deflection") == 0 && i + 1 < argc)
    {
      if (!parseDouble(argv[++i], relDeflection))
      {
        usage();
        return Exit_Args;
      }
    }
    else if (std::wcscmp(argv[i], L"--angle") == 0 && i + 1 < argc)
    {
      if (!parseDouble(argv[++i], angle))
      {
        usage();
        return Exit_Args;
      }
    }
    else if (argv[i][0] == L'-' && argv[i][1] == L'-')
    {
      usage();
      return Exit_Args;
    }
    else
    {
      positional.push_back(argv[i]);
    }
  }
  if (positional.size() != 2)
  {
    usage();
    return Exit_Args;
  }

  try
  {
    return convert(positional[0], positional[1], relDeflection, angle);
  }
  catch (const Standard_Failure& e)
  {
    std::fprintf(stderr, "error: %s\n", e.what());
    return Exit_Read;
  }
  catch (const std::exception& e)
  {
    std::fprintf(stderr, "error: %s\n", e.what());
    return Exit_Read;
  }
}
