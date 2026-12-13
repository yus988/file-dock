cmake_minimum_required(VERSION 3.21)

project(fd_step2mesh VERSION 1.0.0 LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

find_package(OpenCASCADE CONFIG REQUIRED)

add_executable(fd-step2mesh
  src/main.cpp
  src/mesh_format.cpp
  src/selftest.cpp
)

target_include_directories(fd-step2mesh PRIVATE ${OpenCASCADE_INCLUDE_DIR})
target_compile_definitions(fd-step2mesh PRIVATE UNICODE _UNICODE NOMINMAX WIN32_LEAN_AND_MEAN _USE_MATH_DEFINES)
# /EHa: OSD::SetSignal で構造化例外（アクセス違反など）を Standard_Failure に変えて受け取るため。
target_compile_options(fd-step2mesh PRIVATE /EHa /utf-8 /W3)

# 使う toolkit だけをリンクする（DLL の依存はこれに引かれて決まる）。
target_link_libraries(fd-step2mesh PRIVATE
  TKDESTEP
  TKDEIGES
  TKRWMesh
  TKXCAF
  TKMesh
  TKBO
  TKPrim
)
