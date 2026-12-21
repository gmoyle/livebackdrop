cmake_minimum_required(VERSION 3.20)
project(LiveBackdropCam LANGUAGES CXX)

# The "LiveBackdrop Camera" DirectShow virtual camera. Build once per
# architecture; the 32-bit DLL serves 32-bit meeting apps.
#   cmake -S . -B build64 -A x64   && cmake --build build64 --config Release
#   cmake -S . -B build32 -A Win32 && cmake --build build32 --config Release

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

if(CMAKE_SIZEOF_VOID_P EQUAL 8)
  set(LBC_NAME LiveBackdropCam64)
else()
  set(LBC_NAME LiveBackdropCam32)
endif()

add_library(LiveBackdropCam SHARED
  src/dllmain.cpp
  src/filter.cpp
  src/frame_queue.cpp
  src/convert.cpp
  src/LiveBackdropCam.def)

set_target_properties(LiveBackdropCam PROPERTIES OUTPUT_NAME ${LBC_NAME} PREFIX "")
target_compile_definitions(LiveBackdropCam PRIVATE UNICODE _UNICODE WIN32_LEAN_AND_MEAN NOMINMAX)
target_link_libraries(LiveBackdropCam PRIVATE strmiids ole32 oleaut32 uuid advapi32 winmm)

if(MSVC)
  target_compile_options(LiveBackdropCam PRIVATE /W4 /permissive-)
  # No dependency on the VC++ redistributable: the DLL is loaded into other apps.
  set_property(TARGET LiveBackdropCam PROPERTY MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
else()
  target_compile_options(LiveBackdropCam PRIVATE -Wall -Wextra -Wno-unknown-pragmas)
  target_link_options(LiveBackdropCam PRIVATE -static -static-libgcc -static-libstdc++)
endif()
