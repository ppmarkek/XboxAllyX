cmake_minimum_required(VERSION 3.21)
project(AllyFlowNative LANGUAGES CXX)

if(NOT CMAKE_SIZEOF_VOID_P EQUAL 8)
    message(FATAL_ERROR "AllyFlow.Native is x64 only")
endif()

set(ADLX_ROOT "${CMAKE_CURRENT_SOURCE_DIR}/third_party/ADLX" CACHE PATH "ADLX SDK checkout")
if(NOT EXISTS "${ADLX_ROOT}/SDK/Include/ADLX.h")
    message(FATAL_ERROR "ADLX SDK not found at ${ADLX_ROOT}. Run native/fetch-adlx.ps1 first.")
endif()

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
# Static CRT: the DLL and the tool run without a VC++ redistributable.
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")

set(CMAKE_RUNTIME_OUTPUT_DIRECTORY "${CMAKE_CURRENT_SOURCE_DIR}/out/bin")
set(CMAKE_LIBRARY_OUTPUT_DIRECTORY "${CMAKE_CURRENT_SOURCE_DIR}/out/bin")
set(CMAKE_ARCHIVE_OUTPUT_DIRECTORY "${CMAKE_CURRENT_SOURCE_DIR}/out/lib")

add_compile_definitions(UNICODE _UNICODE WIN32_LEAN_AND_MEAN NOMINMAX)
add_compile_options(/utf-8 /permissive-)

# ---- AllyFlow.Native.dll ----
add_library(AllyFlowNative SHARED
    src/allyflow_native.cpp
    "${ADLX_ROOT}/SDK/ADLXHelper/Windows/Cpp/ADLXHelper.cpp"
    "${ADLX_ROOT}/SDK/Platform/Windows/WinAPIs.cpp"
)
set_target_properties(AllyFlowNative PROPERTIES OUTPUT_NAME "AllyFlow.Native")
target_compile_definitions(AllyFlowNative PRIVATE ALLYFLOW_NATIVE_EXPORTS)
target_include_directories(AllyFlowNative
    PUBLIC  "${CMAKE_CURRENT_SOURCE_DIR}/include" "${CMAKE_CURRENT_SOURCE_DIR}/src"
    PRIVATE "${ADLX_ROOT}")
# /W4 for our sources only; the ADLX helper sources keep the default level.
set_source_files_properties(src/allyflow_native.cpp diag/main.cpp PROPERTIES COMPILE_OPTIONS "/W4")

# ---- allyflow-diag.exe ----
add_executable(allyflow-diag diag/main.cpp)
target_link_libraries(allyflow-diag PRIVATE AllyFlowNative)
