#include "mesh_format.h"

#include <Poly_Triangle.hxx>
#include <RWMesh_FaceIterator.hxx>
#include <gp_Dir.hxx>
#include <gp_Pnt.hxx>
#include <gp_Vec.hxx>

#include <cmath>
#include <cstdio>
#include <cstring>

namespace fdmesh
{

namespace
{

const char kMagic[8] = {'F', 'D', 'M', 'E', 'S', 'H', 0x00, 0x01};

void normalize(float* v)
{
  const double len = std::sqrt((double)v[0] * v[0] + (double)v[1] * v[1] + (double)v[2] * v[2]);
  if (len > 1e-20)
  {
    v[0] = (float)(v[0] / len);
    v[1] = (float)(v[1] / len);
    v[2] = (float)(v[2] / len);
  }
  else
  {
    v[0] = 0.0f;
    v[1] = 0.0f;
    v[2] = 1.0f;
  }
}

// x86/x64 はリトルエンディアンなので、そのまま書く。
bool putU32(FILE* f, uint32_t v)
{
  return std::fwrite(&v, 4, 1, f) == 1;
}

bool putFloats(FILE* f, const float* p, size_t n)
{
  return n == 0 || std::fwrite(p, sizeof(float), n, f) == n;
}

bool getU32(FILE* f, uint32_t& v)
{
  return std::fread(&v, 4, 1, f) == 1;
}

} // namespace

void appendFace(Part& part, const RWMesh_FaceIterator& face)
{
  const uint32_t base = (uint32_t)(part.positions.size() / 3);
  const int nodeLower = face.NodeLower();
  const int nodeUpper = face.NodeUpper();
  const bool hasNormals = face.HasNormals();

  for (int i = nodeLower; i <= nodeUpper; ++i)
  {
    const gp_Pnt p = face.NodeTransformed(i);
    part.positions.push_back((float)p.X());
    part.positions.push_back((float)p.Y());
    part.positions.push_back((float)p.Z());
    if (hasNormals)
    {
      // NormalTransformed は位置の変換と face の向き（REVERSED）を当てた値を返す。
      const gp_Dir n = face.NormalTransformed(i);
      part.normals.push_back((float)n.X());
      part.normals.push_back((float)n.Y());
      part.normals.push_back((float)n.Z());
    }
    else
    {
      part.normals.push_back(0.0f);
      part.normals.push_back(0.0f);
      part.normals.push_back(0.0f);
    }
  }

  const size_t firstIndex = part.indices.size();
  for (int e = face.ElemLower(); e <= face.ElemUpper(); ++e)
  {
    // TriangleOriented は face が REVERSED なら巻きを反転して返す。
    const Poly_Triangle tri = face.TriangleOriented(e);
    int n1, n2, n3;
    tri.Get(n1, n2, n3);
    part.indices.push_back(base + (uint32_t)(n1 - nodeLower));
    part.indices.push_back(base + (uint32_t)(n2 - nodeLower));
    part.indices.push_back(base + (uint32_t)(n3 - nodeLower));
  }

  if (!hasNormals)
  {
    // 三角形分割に法線が無いときは、三角形の面積で重みを付けた平均にする。
    float* nrm = part.normals.data();
    const float* pos = part.positions.data();
    for (size_t k = firstIndex; k < part.indices.size(); k += 3)
    {
      const uint32_t a = part.indices[k], b = part.indices[k + 1], c = part.indices[k + 2];
      const gp_Vec ab(pos[b * 3] - pos[a * 3], pos[b * 3 + 1] - pos[a * 3 + 1], pos[b * 3 + 2] - pos[a * 3 + 2]);
      const gp_Vec ac(pos[c * 3] - pos[a * 3], pos[c * 3 + 1] - pos[a * 3 + 1], pos[c * 3 + 2] - pos[a * 3 + 2]);
      const gp_Vec cr = ab.Crossed(ac);
      for (uint32_t v : {a, b, c})
      {
        nrm[v * 3] += (float)cr.X();
        nrm[v * 3 + 1] += (float)cr.Y();
        nrm[v * 3 + 2] += (float)cr.Z();
      }
    }
  }
  for (size_t v = base; v < part.normals.size() / 3; ++v)
    normalize(&part.normals[v * 3]);
}

bool writeFdmesh(const std::wstring& path, const std::vector<Part>& parts)
{
  FILE* f = _wfopen(path.c_str(), L"wb");
  if (f == nullptr)
    return false;
  std::vector<char> buffer(1 << 20);
  std::setvbuf(f, buffer.data(), _IOFBF, buffer.size());

  bool ok = std::fwrite(kMagic, 1, 8, f) == 8 && putU32(f, (uint32_t)parts.size());
  for (const Part& p : parts)
  {
    if (!ok)
      break;
    const uint32_t vertexCount = (uint32_t)(p.positions.size() / 3);
    const uint32_t triangleCount = (uint32_t)(p.indices.size() / 3);
    ok = putU32(f, (uint32_t)p.name.size()) && (p.name.empty() || std::fwrite(p.name.data(), 1, p.name.size(), f) == p.name.size()) &&
         putFloats(f, p.rgba.data(), 4) && putU32(f, vertexCount) && putU32(f, triangleCount) &&
         putFloats(f, p.positions.data(), p.positions.size()) && putFloats(f, p.normals.data(), p.normals.size()) &&
         (p.indices.empty() || std::fwrite(p.indices.data(), 4, p.indices.size(), f) == p.indices.size());
  }
  if (std::fclose(f) != 0)
    ok = false;
  return ok;
}

bool readFdmesh(const std::wstring& path, std::vector<Part>& parts, std::string& error)
{
  parts.clear();
  FILE* f = _wfopen(path.c_str(), L"rb");
  if (f == nullptr)
  {
    error = "cannot open";
    return false;
  }
  auto fail = [&](const char* why) {
    std::fclose(f);
    error = why;
    return false;
  };

  char magic[8];
  if (std::fread(magic, 1, 8, f) != 8 || std::memcmp(magic, kMagic, 8) != 0)
    return fail("bad magic");
  uint32_t partCount = 0;
  if (!getU32(f, partCount))
    return fail("truncated header");
  for (uint32_t i = 0; i < partCount; ++i)
  {
    Part p;
    uint32_t nameLen = 0, vertexCount = 0, triangleCount = 0;
    if (!getU32(f, nameLen) || nameLen > (1u << 20))
      return fail("bad name length");
    p.name.resize(nameLen);
    if (nameLen > 0 && std::fread(p.name.data(), 1, nameLen, f) != nameLen)
      return fail("truncated name");
    if (std::fread(p.rgba.data(), sizeof(float), 4, f) != 4 || !getU32(f, vertexCount) || !getU32(f, triangleCount))
      return fail("truncated part header");
    p.positions.resize((size_t)vertexCount * 3);
    p.normals.resize((size_t)vertexCount * 3);
    p.indices.resize((size_t)triangleCount * 3);
    if (std::fread(p.positions.data(), sizeof(float), p.positions.size(), f) != p.positions.size() ||
        std::fread(p.normals.data(), sizeof(float), p.normals.size(), f) != p.normals.size() ||
        std::fread(p.indices.data(), 4, p.indices.size(), f) != p.indices.size())
      return fail("truncated arrays");
    for (uint32_t idx : p.indices)
      if (idx >= vertexCount)
        return fail("index out of range");
    for (size_t v = 0; v < p.normals.size(); v += 3)
    {
      const double len = std::sqrt((double)p.normals[v] * p.normals[v] + (double)p.normals[v + 1] * p.normals[v + 1] +
                                   (double)p.normals[v + 2] * p.normals[v + 2]);
      if (std::fabs(len - 1.0) > 1e-3)
        return fail("normal is not unit length");
    }
    parts.push_back(std::move(p));
  }
  if (std::fgetc(f) != EOF)
    return fail("trailing bytes");
  std::fclose(f);
  return true;
}

} // namespace fdmesh
