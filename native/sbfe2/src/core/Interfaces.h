// SB Frame Engine 2.0 - module interfaces and shared GPU resources.
//   motion       ISbMotion        (BlockMotion, FlowMotion)
//   generation   ISbGenerator     (BlendGen, InterpGen, SynthGen, ExtrapGen)
//   pacing       OutputScheduler  (pure, src/pacing)
//   cost control CostController   (pure, src/control)
//   capture      ICapture         (src/live)
#pragma once
#include "../gpu/GpuKit.h"
#include "Modes.h"
#include "Types.h"
#include <memory>
#include <string>
#include <vector>

namespace sbfe2 {

struct Geometry {
    UINT capW = 0, capH = 0;      // frame size
    UINT procW = 0, procH = 0;    // analysis size
    DXGI_FORMAT frameFmt = DXGI_FORMAT_R8G8B8A8_UNORM;
    bool hdr = false;             // float frames
};

struct FrameSlot {
    Tex color;                    // copy of the source frame
    std::vector<Tex> pyr;         // luma pyramid, [0] = analysis size
};

// One vector field: xy = vector (proc px), z = match error, w = confidence.
struct Field {
    const Tex* tex = nullptr;
    float cell = 1;               // proc px per texel
};
struct MotionOutput {
    Field fwd;                    // A -> B at A positions
    Field bwd;                    // B -> A at B positions
};

class ISbMotion {
public:
    virtual ~ISbMotion() = default;
    virtual void Configure(Gpu& gpu, const Geometry& g, const ModeProfile& p, int levels) = 0;
    // seeds: vectors of another estimator used as extra starting points (may be null)
    virtual void Analyze(Gpu& gpu, const FrameSlot& a, const FrameSlot& b, const MotionOutput* seeds) = 0;
    virtual MotionOutput Output() const = 0;
    virtual void Reset() = 0;
};

struct GenContext {
    const FrameSlot* a = nullptr;
    const FrameSlot* b = nullptr;
    MotionOutput motion;                         // with consistency confidence
    ID3D11ShaderResourceView* bwdPrev = nullptr; // previous pair's B -> A (prediction only)
    ID3D11ShaderResourceView* hold = nullptr;    // regional mismatch weight
};
class ISbGenerator {
public:
    virtual ~ISbGenerator() = default;
    virtual void Configure(const Geometry& g, const ModeProfile& p) = 0;
    // The frame at the fixed phase into out (UAV).
    virtual void Generate(Gpu& gpu, const GenContext& c, float phase, const Tex& out) = 0;
};

std::unique_ptr<ISbMotion> MakeBlockMotion();
std::unique_ptr<ISbMotion> MakeFlowMotion();
std::unique_ptr<ISbGenerator> MakeGenerator(const ModeProfile& p);

}  // namespace sbfe2
