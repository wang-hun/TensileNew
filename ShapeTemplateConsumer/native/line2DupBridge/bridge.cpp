#include "line2Dup.h"
#include <algorithm>
#include <cmath>
#include <cstring>
#include <memory>
#include <stdexcept>
#include <string>
#include <vector>

struct ShapeMatchResult { int x, y, width, height; float angle, scale, score; };
struct ShapeDetector {
    line2Dup::Detector detector;
    std::vector<std::pair<float, float>> poses;
};

static void set_error(char* buffer, int capacity, const char* message) {
    if (buffer && capacity > 0) strncpy_s(buffer, capacity, message, _TRUNCATE);
}

extern "C" __declspec(dllexport) void* shape_load_model(
    const unsigned char* yaml, int yaml_length, char* error, int error_capacity) {
    try {
        if (!yaml || yaml_length <= 0) throw std::runtime_error("The model YAML buffer is empty");
        const std::string text(reinterpret_cast<const char*>(yaml), static_cast<size_t>(yaml_length));
        cv::FileStorage storage(text, cv::FileStorage::READ | cv::FileStorage::MEMORY);
        if (!storage.isOpened()) throw std::runtime_error("model.yml is not a valid OpenCV YAML document");
        const cv::FileNode root = storage.root();
        if (static_cast<std::string>(root["dice_template_format"]) != "line2Dup" ||
            static_cast<int>(root["dice_template_version"]) != 1 ||
            static_cast<std::string>(root["input_pixel_format"]) != "GRAY8")
            throw std::runtime_error("Unsupported line2Dup model format");

        std::vector<int> thresholds;
        root["T"] >> thresholds;
        const int num_features = static_cast<int>(root["num_features"]);
        const float weak_threshold = static_cast<float>(root["weak_threshold"]);
        const float strong_threshold = static_cast<float>(root["strong_threshold"]);
        const cv::FileNode poses_node = root["poses"];
        const cv::FileNode templates_node = root["template_pyramids"];
        if (num_features <= 0 || thresholds.empty() || poses_node.empty() || templates_node.empty() ||
            poses_node.size() != templates_node.size())
            throw std::runtime_error("The trained feature pyramids and pose table are incomplete");

        auto result = std::make_unique<ShapeDetector>();
        result->detector = line2Dup::Detector(num_features, thresholds, weak_threshold, strong_threshold);
        result->detector.readClass(root, "shape");
        for (const auto& pose_node : poses_node) {
            const float angle = static_cast<float>(pose_node["angle"]);
            const float scale = static_cast<float>(pose_node["scale"]);
            if (!std::isfinite(angle) || !std::isfinite(scale) || scale <= 0)
                throw std::runtime_error("The model contains an invalid pose");
            result->poses.emplace_back(angle, scale);
        }
        if (result->detector.numTemplates("shape") != static_cast<int>(result->poses.size()))
            throw std::runtime_error("The trained feature and pose counts do not match");
        return result.release();
    } catch (const std::exception& exception) {
        set_error(error, error_capacity, exception.what());
        return nullptr;
    }
}

static int match_gray(ShapeDetector& detector, const cv::Mat& gray, float threshold, float overlap,
    int region_x, int region_y, int region_width, int region_height,
    ShapeMatchResult* output, int capacity) {
    if (gray.cols < 32 || gray.rows < 32 || !output || capacity <= 0)
        throw std::runtime_error("Invalid image or output buffer");
    if (!std::isfinite(threshold) || threshold < 0 || threshold > 100 ||
        !std::isfinite(overlap) || overlap < 0 || overlap > 1)
        throw std::runtime_error("Invalid matching threshold or overlap");
    if (region_x < 0 || region_y < 0 || region_width <= 0 || region_height <= 0 ||
        region_x > gray.cols - region_width || region_y > gray.rows - region_height)
        throw std::runtime_error("Invalid detection region");

    const cv::Rect area(region_x, region_y, region_width, region_height);
    int largest_width = 0, largest_height = 0;
    for (int id = 0; id < static_cast<int>(detector.poses.size()); ++id) {
        const auto& model = detector.detector.getTemplates("shape", id)[0];
        largest_width = std::max(largest_width, model.width);
        largest_height = std::max(largest_height, model.height);
    }
    constexpr int margin = 32;
    int padded_width = std::max(region_width + 2 * margin, largest_width + 2 * margin);
    int padded_height = std::max(region_height + 2 * margin, largest_height + 2 * margin);
    padded_width = (padded_width + 15) / 16 * 16;
    padded_height = (padded_height + 15) / 16 * 16;
    cv::Mat padded;
    cv::copyMakeBorder(gray(area), padded, margin, padded_height - region_height - margin,
        margin, padded_width - region_width - margin, cv::BORDER_CONSTANT);

    const auto matches = detector.detector.match(padded, threshold, {"shape"});
    std::vector<cv::Rect> accepted;
    int count = 0;
    for (const auto& match : matches) {
        const auto& model = detector.detector.getTemplates("shape", match.template_id)[0];
        const cv::Rect box(match.x - margin + region_x, match.y - margin + region_y, model.width, model.height);
        if (box.x < 0 || box.y < 0 || box.x + box.width > gray.cols || box.y + box.height > gray.rows ||
            (box & area) != box) continue;
        bool duplicate = false;
        for (const auto& prior : accepted) {
            const double intersection = (box & prior).area();
            const double union_area = box.area() + prior.area() - intersection;
            if (union_area > 0 && intersection / union_area > overlap) { duplicate = true; break; }
        }
        if (duplicate) continue;
        if (count == capacity) break;
        accepted.push_back(box);
        const auto pose = detector.poses.at(match.template_id);
        output[count++] = {box.x, box.y, box.width, box.height, pose.first, pose.second, match.similarity};
    }
    return count;
}

extern "C" __declspec(dllexport) int shape_match_bgra32(
    void* handle, const unsigned char* pixels, int width, int height, int stride,
    float threshold, float overlap, int region_x, int region_y, int region_width, int region_height,
    ShapeMatchResult* output, int capacity, char* error, int error_capacity) {
    try {
        if (!handle || !pixels || width <= 0 || height <= 0 || stride < width * 4)
            throw std::runtime_error("Invalid BGRA32 image buffer");
        cv::Mat bgra(height, width, CV_8UC4, const_cast<unsigned char*>(pixels), stride);
        cv::Mat gray;
        cv::cvtColor(bgra, gray, cv::COLOR_BGRA2GRAY);
        return match_gray(*static_cast<ShapeDetector*>(handle), gray, threshold, overlap,
            region_x, region_y, region_width, region_height, output, capacity);
    } catch (const std::exception& exception) {
        set_error(error, error_capacity, exception.what());
        return -1;
    }
}

extern "C" __declspec(dllexport) int shape_match_gray8(
    void* handle, const unsigned char* pixels, int width, int height, int stride,
    float threshold, float overlap, int region_x, int region_y, int region_width, int region_height,
    ShapeMatchResult* output, int capacity, char* error, int error_capacity) {
    try {
        if (!handle || !pixels || width <= 0 || height <= 0 || stride < width)
            throw std::runtime_error("Invalid GRAY8 image buffer");
        const cv::Mat gray(height, width, CV_8UC1, const_cast<unsigned char*>(pixels), stride);
        return match_gray(*static_cast<ShapeDetector*>(handle), gray, threshold, overlap,
            region_x, region_y, region_width, region_height, output, capacity);
    } catch (const std::exception& exception) {
        set_error(error, error_capacity, exception.what());
        return -1;
    }
}

extern "C" __declspec(dllexport) int shape_match_encoded(
    void* handle, const unsigned char* encoded, int encoded_length,
    float threshold, float overlap, ShapeMatchResult* output, int capacity, char* error, int error_capacity) {
    try {
        if (!handle || !encoded || encoded_length <= 0) throw std::runtime_error("Invalid encoded image buffer");
        cv::Mat bytes(1, encoded_length, CV_8UC1, const_cast<unsigned char*>(encoded));
        cv::Mat gray = cv::imdecode(bytes, cv::IMREAD_GRAYSCALE);
        if (gray.empty()) throw std::runtime_error("The encoded image could not be decoded");
        return match_gray(*static_cast<ShapeDetector*>(handle), gray, threshold, overlap,
            0, 0, gray.cols, gray.rows, output, capacity);
    } catch (const std::exception& exception) {
        set_error(error, error_capacity, exception.what());
        return -1;
    }
}

extern "C" __declspec(dllexport) void shape_destroy(void* handle) {
    delete static_cast<ShapeDetector*>(handle);
}
