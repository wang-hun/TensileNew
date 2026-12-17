# ED_Lib snapshot

Source: CihanTopal/ED_Lib, commit `69b8d081bd6d28192d816ec0ed02aff9186d73c1`.

The upstream sources, examples, README, and MIT LICENSE are preserved here. `ED.h` and `EDColor.h` replace the upstream `opencv2/opencv.hpp` umbrella include with explicit core/imgproc/imgcodecs includes because the project-local OpenCV snapshot does not contain that umbrella header. The DICE native bridge compiles the ED, EDPF, EDLines, EDCircles, EDColor, and NFA sources against the existing project-local OpenCV headers and library; it does not invoke the upstream CMake project or download dependencies.

This consumer runs independent EDCircles instances for up to four template ROIs concurrently. The mutable lookup caches in `NFA.cpp` therefore use `thread_local` storage; their initialization and mathematical operations are otherwise unchanged from the DICE snapshot.
