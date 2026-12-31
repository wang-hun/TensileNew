#include "line2Dup.h"
#include <algorithm>
#include <cmath>
#include <cstring>
#include <memory>
#include <stdexcept>
#include <vector>

struct ShapeMatch { int x, y, width, height; float angle, scale, score; };
struct ShapeDetector {
    line2Dup::Detector detector{64, {4, 4}};
    std::vector<std::pair<float, float>> poses;
};
static void set_error(char* buffer, int capacity, const char* message) {
    if (buffer && capacity > 0) strncpy_s(buffer, capacity, message, _TRUNCATE);
}
extern "C" __declspec(dllexport) void* shape_create(
    const unsigned char* pixels, int width, int height, int stride,
    float angle_min, float angle_max, float angle_step, float scale_min, float scale_max, float scale_step,
    int (__cdecl* on_progress)(int, int), char* error, int error_capacity) {
    try {
        cv::Mat input(height, width, CV_8UC1, const_cast<unsigned char*>(pixels), stride);
        const int margin = static_cast<int>(std::ceil(std::hypot(width, height) * scale_max / 2));
        const int side = 2 * margin + 32;
        if (side > 8192) throw std::runtime_error("Template and maximum scale exceed the 8192 pixel training limit");
        cv::Mat mask(height, width, CV_8UC1, cv::Scalar(255));
        auto result = std::make_unique<ShapeDetector>();
        std::vector<std::pair<float, float>> poses;
        for (float scale = scale_min; scale <= scale_max + 0.0001f; scale += scale_step) {
            for (float angle = angle_min; angle <= angle_max + 0.0001f; angle += angle_step) {
                poses.emplace_back(angle, scale);
            }
        }
        const int total = static_cast<int>(poses.size());
        for (int index = 0; index < total; ++index) {
            if (on_progress && !on_progress(index, total)) return nullptr;
            const auto [angle, scale] = poses[index];
            const double radians = angle * CV_PI / 180.0;
            const double cosine = std::abs(std::cos(radians));
            const double sine = std::abs(std::sin(radians));
            const int canvas_width = std::max(32, static_cast<int>(std::ceil(scale * (width * cosine + height * sine))) + 32);
            const int canvas_height = std::max(32, static_cast<int>(std::ceil(scale * (width * sine + height * cosine))) + 32);
            cv::Mat transform = cv::getRotationMatrix2D(cv::Point2f(width / 2.0f, height / 2.0f), angle, scale);
            transform.at<double>(0, 2) += (canvas_width - width) / 2.0;
            transform.at<double>(1, 2) += (canvas_height - height) / 2.0;
            cv::Mat transformed, transformed_mask;
            cv::warpAffine(input, transformed, transform, cv::Size(canvas_width, canvas_height));
            cv::warpAffine(mask, transformed_mask, transform, cv::Size(canvas_width, canvas_height), cv::INTER_NEAREST);
            int id = result->detector.addTemplate(transformed, "shape", transformed_mask);
            if (id >= 0) {
                if (id != static_cast<int>(result->poses.size())) throw std::runtime_error("Unexpected template identifier");
                result->poses.emplace_back(angle, scale);
            }
        }
        if (on_progress && !on_progress(total, total)) return nullptr;
        if (result->poses.empty()) throw std::runtime_error("Template has insufficient edge features");
        return result.release();
    } catch (const std::exception& exception) { set_error(error, error_capacity, exception.what()); return nullptr; }
}
extern "C" __declspec(dllexport) int shape_match(
    void* handle, const unsigned char* pixels, int width, int height, int stride,
    float threshold, float overlap, int mask_x, int mask_y, int mask_width, int mask_height,
    ShapeMatch* output, int capacity, char* error, int error_capacity) {
    try {
        if (!handle || !pixels || width < 32 || height < 32) throw std::runtime_error("Invalid image or template");
        if (mask_x < 0 || mask_y < 0 || mask_width <= 0 || mask_height <= 0 ||
            mask_x > width - mask_width || mask_y > height - mask_height)
            throw std::runtime_error("Invalid detection mask");
        const cv::Rect mask_area(mask_x, mask_y, mask_width, mask_height);
        auto& detector = *static_cast<ShapeDetector*>(handle);
        cv::Mat source(height, width, CV_8UC1, const_cast<unsigned char*>(pixels), stride);
        cv::Mat cropped = source(mask_area);
        int largest_width = 0, largest_height = 0;
        for (int id = 0; id < static_cast<int>(detector.poses.size()); ++id) {
            const auto& shape = detector.detector.getTemplates("shape", id)[0];
            largest_width = std::max(largest_width, shape.width);
            largest_height = std::max(largest_height, shape.height);
        }
        const int margin = 32;
        int padded_width = std::max(mask_width + 2 * margin, largest_width + 2 * margin);
        int padded_height = std::max(mask_height + 2 * margin, largest_height + 2 * margin);
        padded_width = (padded_width + 15) / 16 * 16;
        padded_height = (padded_height + 15) / 16 * 16;
        cv::Mat padded;
        cv::copyMakeBorder(cropped, padded, margin, padded_height - mask_height - margin,
            margin, padded_width - mask_width - margin, cv::BORDER_CONSTANT);
        auto matches = detector.detector.match(padded, threshold, {"shape"});
        std::vector<cv::Rect> accepted;
        int count = 0;
        for (const auto& match : matches) {
            const auto& shape = detector.detector.getTemplates("shape", match.template_id)[0];
            cv::Rect box(match.x - margin + mask_x, match.y - margin + mask_y, shape.width, shape.height);
            if (box.x < 0 || box.y < 0 || box.x + box.width > width || box.y + box.height > height) continue;
            if ((box & mask_area) != box) continue;
            bool duplicate = false;
            for (const auto& prior : accepted) {
                const double intersection = (box & prior).area();
                if (intersection / (box.area() + prior.area() - intersection) > overlap) { duplicate = true; break; }
            }
            if (duplicate) continue;
            if (count == capacity) break;
            accepted.push_back(box);
            const auto pose = detector.poses.at(match.template_id);
            output[count++] = {box.x, box.y, box.width, box.height, pose.first, pose.second, match.similarity};
        }
        return count;
    } catch (const std::exception& exception) { set_error(error, error_capacity, exception.what()); return -1; }
}
extern "C" __declspec(dllexport) void shape_destroy(void* handle) { delete static_cast<ShapeDetector*>(handle); }
