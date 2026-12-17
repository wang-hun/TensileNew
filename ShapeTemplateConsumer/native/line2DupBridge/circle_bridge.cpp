#include "EDCircles.h"
#include <algorithm>
#include <cmath>
#include <cstdio>
#include <exception>

struct EdCircleResult {
    double center_x;
    double center_y;
    double radius;
};

extern "C" __declspec(dllexport) int ed_find_circles(
    const unsigned char* pixels, int width, int height, int stride,
    double min_radius, double max_radius, EdCircleResult* output, int capacity,
    char* error, int error_capacity) {
    try {
        if (!pixels || !output || width < 16 || height < 16 || stride < width ||
            capacity <= 0 || min_radius < 0 || max_radius < min_radius)
            return -1;

        cv::Mat image(height, width, CV_8UC1, const_cast<unsigned char*>(pixels), stride);
        EDCircles detector(image);
        auto circles = detector.getCircles();
        std::sort(circles.begin(), circles.end(), [](const mCircle& left, const mCircle& right) {
            return left.r > right.r;
        });
        int count = 0;
        for (const auto& circle : circles) {
            double x = circle.center.x;
            double y = circle.center.y;
            double radius = circle.r;
            if (!std::isfinite(x) || !std::isfinite(y) || !std::isfinite(radius) ||
                radius < min_radius || radius > max_radius ||
                x - radius < 2 || y - radius < 2 ||
                x + radius >= width - 2 || y + radius >= height - 2) continue;
            output[count++] = {x, y, radius};
            if (count == capacity) break;
        }
        return count;
    } catch (const std::exception& exception) {
        if (error && error_capacity > 0)
            std::snprintf(error, error_capacity, "%s", exception.what());
        return -1;
    } catch (...) {
        if (error && error_capacity > 0)
            std::snprintf(error, error_capacity, "Unknown EDCircles error");
        return -1;
    }
}
