#include "line2Dup.h"
#include <cmath>
#include <iostream>
#include <stdexcept>
#include <string>
#include <vector>

struct ShapeMatchResult { int x, y, width, height; float angle, scale, score; };
extern "C" void* shape_load_model(const unsigned char*, int, char*, int);
extern "C" int shape_match_bgra32(void*, const unsigned char*, int, int, int, float, float,
    int, int, int, int, ShapeMatchResult*, int, char*, int);
extern "C" void shape_destroy(void*);

int main() {
    try {
        cv::Mat target_template(96, 96, CV_8UC1, cv::Scalar(0));
        unsigned int state = 0x12345678u;
        for (int y = 8; y < 88; ++y) {
            for (int x = 8; x < 88; ++x) {
                state ^= state << 13;
                state ^= state >> 17;
                state ^= state << 5;
                target_template.at<unsigned char>(y, x) = static_cast<unsigned char>(state & 0xff);
            }
        }

        line2Dup::Detector trained(64, {4, 8}, 30.0f, 60.0f);
        cv::Mat mask(target_template.size(), CV_8UC1, cv::Scalar(255));
        if (trained.addTemplate(target_template, "shape", mask) != 0)
            throw std::runtime_error("Synthetic line2Dup training did not produce template id zero");

        cv::FileStorage storage("", cv::FileStorage::WRITE | cv::FileStorage::MEMORY | cv::FileStorage::FORMAT_YAML);
        storage << "dice_template_format" << "line2Dup";
        storage << "dice_template_version" << 1;
        storage << "input_pixel_format" << "GRAY8";
        storage << "template_width" << target_template.cols;
        storage << "template_height" << target_template.rows;
        storage << "T" << std::vector<int>{4, 8};
        storage << "type" << "ColorGradient";
        storage << "num_features" << 64;
        storage << "weak_threshold" << 30.0f;
        storage << "strong_threshold" << 60.0f;
        trained.writeClass("shape", storage);
        storage << "poses" << "[" << "{" << "angle" << 0.0f << "scale" << 1.0f << "}" << "]";
        const std::string yaml = storage.releaseAndGetString();

        std::vector<unsigned char> frame(240 * 200 * 4, 0);
        constexpr int expected_x = 113, expected_y = 61;
        for (int y = 0; y < target_template.rows; ++y) {
            for (int x = 0; x < target_template.cols; ++x) {
                const auto value = target_template.at<unsigned char>(y, x);
                const int index = ((expected_y + y) * 240 + expected_x + x) * 4;
                frame[index] = value;
                frame[index + 1] = value;
                frame[index + 2] = value;
                frame[index + 3] = 255;
            }
        }

        char error[2048]{};
        void* detector = shape_load_model(reinterpret_cast<const unsigned char*>(yaml.data()),
            static_cast<int>(yaml.size()), error, static_cast<int>(sizeof(error)));
        if (!detector) throw std::runtime_error(std::string("Native YAML restore failed: ") + error);
        ShapeMatchResult result[8]{};
        int count = shape_match_bgra32(detector, frame.data(), 240, 200, 240 * 4,
            60.0f, 0.3f, 0, 0, 240, 200, result, 8, error, static_cast<int>(sizeof(error)));
        shape_destroy(detector);
        if (count < 0) throw std::runtime_error(std::string("Native match failed: ") + error);
        if (count != 1) throw std::runtime_error("Expected exactly one match after restoring the trained model");
        std::cout << "Observed native match x=" << result[0].x << ", y=" << result[0].y
                  << ", width=" << result[0].width << ", height=" << result[0].height
                  << ", score=" << result[0].score << std::endl;
        if (std::abs(result[0].x - (expected_x + 4)) > 1 || std::abs(result[0].y - (expected_y + 4)) > 1)
            throw std::runtime_error("Restored model did not match at the expected source-pixel position");
        std::cout << "Native model reload/match passed: count=" << count << ", x=" << result[0].x
                  << ", y=" << result[0].y << ", score=" << result[0].score << std::endl;
        return 0;
    } catch (const std::exception& exception) {
        std::cerr << exception.what() << std::endl;
        return 1;
    }
}
