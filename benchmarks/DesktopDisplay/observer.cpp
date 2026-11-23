// Compiler: cl /EHsc /std:c++17 observer.cpp user32.lib gdi32.lib
// Only the two marked pixels are decoded. No desktop image is written or transmitted.
#include <windows.h>
#include <algorithm>
#include <cmath>
#include <cstdio>
#include <fstream>
#include <stdexcept>
#include <string>

static int decode(const BYTE* first, const BYTE* second) {
    int id = 0;
    for (int c = 2; c >= 0; --c) {
        int nibble = first[c] / 16;
        if (std::abs(first[c] - (8 + 16 * nibble)) > 2 || std::abs(first[c] + second[c] - 255) > 3) return -1;
        id = id * 16 + nibble;
    }
    return id;
}

static int observe(int x, int y0, int y1, const std::string& dir, int seconds, bool calibrationOnly) {
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    int top = std::min(y0, y1), height = std::abs(y0 - y1) + 1;
    HDC desktop = GetDC(nullptr), memory = CreateCompatibleDC(desktop);
    BITMAPINFO info{};
    info.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    info.bmiHeader.biWidth = 1;
    info.bmiHeader.biHeight = -height;
    info.bmiHeader.biPlanes = 1;
    info.bmiHeader.biBitCount = 32;
    info.bmiHeader.biCompression = BI_RGB;
    void* bytes = nullptr;
    auto bitmap = CreateDIBSection(desktop, &info, DIB_RGB_COLORS, &bytes, nullptr, 0);
    if (!bitmap || !memory) throw std::runtime_error("Cannot allocate two-pixel readback");
    auto previous = SelectObject(memory, bitmap);
    std::ofstream csv(dir + "/desktop.csv");
    csv << "qpc,id\n";
    LARGE_INTEGER frequency, start, now;
    QueryPerformanceFrequency(&frequency);
    QueryPerformanceCounter(&start);
    bool calibrated = false;
    while (true) {
        if (!BitBlt(memory, 0, 0, 1, height, desktop, x, top, SRCCOPY | CAPTUREBLT) || !GdiFlush())
            throw std::runtime_error("Desktop readback failed");
        QueryPerformanceCounter(&now);
        auto pixels = static_cast<const BYTE*>(bytes);
        int id = decode(pixels + 4 * (y0 - top), pixels + 4 * (y1 - top));
        csv << now.QuadPart << ',' << id << '\n';
        if (!calibrated && id == 0) {
            calibrated = true;
            std::ofstream(dir + "/observer.ready") << "calibrated\n";
            if (calibrationOnly) break;
        }
        if (now.QuadPart - start.QuadPart > seconds * frequency.QuadPart ||
            (calibrated && GetFileAttributesA((dir + "/batches.json").c_str()) != INVALID_FILE_ATTRIBUTES)) break;
        Sleep(1);
    }
    SelectObject(memory, previous);
    DeleteObject(bitmap);
    DeleteDC(memory);
    ReleaseDC(nullptr, desktop);
    return calibrated ? 0 : 2;
}

int main(int argc, char** argv) {
    bool calibrationOnly = argc == 7 && std::string(argv[6]) == "--calibration-only";
    if (argc != 6 && !calibrationOnly) return 2;
    try { return observe(std::stoi(argv[1]), std::stoi(argv[2]), std::stoi(argv[3]), argv[4], std::stoi(argv[5]), calibrationOnly); }
    catch (const std::exception& e) { std::fprintf(stderr, "%s\n", e.what()); return 1; }
}
