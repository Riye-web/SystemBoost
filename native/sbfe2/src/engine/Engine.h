// SB Frame Engine 2.0 - pipeline.
//
// Data flow (arrival order):
//   source frame n arrives -> copied into the ring -> luma pyramid
//   -> pair (n-1, n), always, with the fixed phases k/M (PairSequencer)
//   -> motion (block and / or flow, both directions) -> per-pixel fusion
//   -> forward / backward confidence -> regional mismatch weight
//   -> every intermediate of the pair, now, at its fixed phase
//   -> the finished frames go to the OutputScheduler, which only spaces them.
// Nothing is read back from the GPU to decide anything: no statistic of the picture
// reaches the CPU, and every pass runs for every pair.
#pragma once
#include "../core/Interfaces.h"
#include "../core/PairSequencer.h"
#include <array>

namespace sbfe2 {

struct GeneratedFrame {
    int index = 0;         // 1..M-1
    float phase = 0;       // k / M (variant D: fraction of the next interval)
    int slot = -1;         // Engine::Out(slot)
};

struct PairResult {
    PairPlan plan;
    int realSlot = -1;              // Engine::Real(slot): the copy of the arrived frame
    std::vector<GeneratedFrame> frames;
    double analysisMs = -1;         // GPU ms (only with blocking timing on)
    std::vector<double> genMs;
};

class Engine {
public:
    static constexpr int kRealSlots = 4;
    static constexpr int kBatches = 3;   // batches whose textures stay valid

    explicit Engine(Gpu& gpu);

    // Allocates for a frame size, a profile and a multiplier. With an unchanged size and format
    // the last source frame is kept, so the next frame still has its predecessor.
    void Configure(UINT w, UINT h, DXGI_FORMAT frameFmt, const ModeProfile& prof, int multiplier);
    const ModeProfile& Profile() const { return prof_; }
    const Geometry& Geo() const { return geo_; }
    int Multiplier() const { return mul_; }

    // A source frame arrived (call in arrival order). `box` = region of src (nullptr = whole).
    // onStage(0) after the analysis, onStage(k) after intermediate k (all commands issued, not finished).
    PairResult OnSourceFrame(ID3D11Texture2D* src, const D3D11_BOX* box, void (*onStage)(void*, int) = nullptr, void* ctx = nullptr);

    const Tex& Out(int slot) const { return out_[size_t(slot)]; }
    const Tex& Real(int slot) const { return slots_[size_t(slot)].color; }

    void Reset();                               // forget the history (size or target change)
    void SetTiming(bool on) { timing_ = on; }   // harness: blocking GPU timestamps
    uint64_t VramBytes() const;
    static DXGI_FORMAT OutputFormat(DXGI_FORMAT frameFmt);

private:
    void BuildPyramid(FrameSlot& s);
    void Analyze(const FrameSlot& a, const FrameSlot& b, GenContext& c);
    Params Base() const;

    Gpu& gpu_;
    Geometry geo_;
    ModeProfile prof_;
    int mul_ = 0;
    PairSequencer seq_;
    std::array<FrameSlot, kRealSlots> slots_;
    int cur_ = -1;
    std::unique_ptr<ISbMotion> block_, flow_;
    std::unique_ptr<ISbGenerator> gen_;
    Tex fuseF_, fuseB_, confF_, confB_, prevConfB_, tileF_, tileB_, hold_;
    bool havePrevB_ = false;
    std::vector<Tex> out_;
    int outPos_ = 0;
    bool timing_ = false;
};

}  // namespace sbfe2
