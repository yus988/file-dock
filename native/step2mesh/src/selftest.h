// --selftest: OCCT で形を作って STEP / IGES に書き、それを変換して結果を検査する。
#pragma once

#include <string>

namespace fdmesh
{

using ConvertFn = int (*)(const std::wstring& input, const std::wstring& output, double relDeflection, double angle);

int runSelftest(const std::wstring& outDir, ConvertFn convert);

} // namespace fdmesh
