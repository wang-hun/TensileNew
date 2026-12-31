cmake_minimum_required(VERSION 3.16)
project(DiceShapeMatching LANGUAGES CXX)

add_library(DiceShapeMatching SHARED bridge.cpp ShapeMatching/line2Dup.cpp)
target_compile_features(DiceShapeMatching PRIVATE cxx_std_17)
set_property(TARGET DiceShapeMatching PROPERTY MSVC_RUNTIME_LIBRARY "MultiThreaded")
target_include_directories(DiceShapeMatching PRIVATE ShapeMatching ShapeMatching/MIPP OpenCV/includes)
target_compile_definitions(DiceShapeMatching PRIVATE MIPP_NO_INTRINSICS)
target_link_libraries(DiceShapeMatching PRIVATE "${CMAKE_CURRENT_SOURCE_DIR}/OpenCV/lib/opencv_world4130.lib")
