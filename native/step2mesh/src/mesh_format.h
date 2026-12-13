// FDMESH 形式（版 1）の part と、書き出し・読み戻し。
#pragma once

#include <array>
#include <cstdint>
#include <string>
#include <vector>

class RWMesh_FaceIterator;

namespace fdmesh
{

struct Part
{
  std::string name;                  // UTF-8
  std::array<float, 4> rgba{};       // 0〜1。色なしなら a = -1
  std::vector<float> positions;      // mm、xyz の並び
  std::vector<float> normals;        // 単位ベクトル、xyz の並び
  std::vector<uint32_t> indices;     // 三角形ごとに 3 つ
};

// 1 つの face の三角形を part に足す（位置・向きの反転は face 側で当てたもの）。
void appendFace(Part& part, const RWMesh_FaceIterator& face);

bool writeFdmesh(const std::wstring& path, const std::vector<Part>& parts);

// 自己試験用。形式を検査しながら読む。失敗したら false と理由。
bool readFdmesh(const std::wstring& path, std::vector<Part>& parts, std::string& error);

} // namespace fdmesh
