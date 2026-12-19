// SB Motion, variant C: bidirectional dense optical flow, coarse to fine.
// Per level: patch inverse search -> densification -> variational refinement.
#include "../core/Interfaces.h"
#include <cmath>

namespace sbfe2 {

namespace {

constexpr UINT kPatch = 8;
// Full-search radius at the coarsest level (level px, at most 12: sb2_flow_coarse). One value
// for every mode: the coarsest pyramid level has the same size in every mode (a finer analysis
// only adds finer levels), so every mode follows motions of the same size.
constexpr int kCoarseRadius = 12;

struct LevelSet {
    Tex patch, dense, ping, pong, coarse;   // coarse: the coarsest level only
    const Tex* final = nullptr;
};

class FlowMotion final : public ISbMotion {
public:
    void Configure(Gpu& gpu, const Geometry& g, const ModeProfile& p, int levels) override {
        geo_ = g;
        prof_ = p;
        stride_ = UINT(p.patchStride);
        for (auto* dir : {&fwd_, &bwd_}) {
            dir->clear();
            UINT w = g.procW, h = g.procH;
            for (int l = 0; l < levels; ++l) {
                LevelSet s;
                const UINT gw = w >= kPatch ? (w - kPatch + stride_ - 1) / stride_ + 1 : 1;
                const UINT gh = h >= kPatch ? (h - kPatch + stride_ - 1) / stride_ + 1 : 1;
                s.patch = gpu.MakeTex(gw, gh, DXGI_FORMAT_R16G16B16A16_FLOAT, true, "motion.patch");
                s.dense = gpu.MakeTex(w, h, DXGI_FORMAT_R16G16B16A16_FLOAT, true, "motion.dense");
                if (l == levels - 1) s.coarse = gpu.MakeTex(gw, gh, DXGI_FORMAT_R16G16B16A16_FLOAT, true, "motion.patch");
                if (p.smoothIters > 0) {
                    s.ping = gpu.MakeTex(w, h, DXGI_FORMAT_R16G16B16A16_FLOAT, true, "motion.dense");
                    if (p.smoothIters > 1) s.pong = gpu.MakeTex(w, h, DXGI_FORMAT_R16G16B16A16_FLOAT, true, "motion.dense");
                }
                dir->push_back(std::move(s));
                w = std::max<UINT>(1, w / 2); h = std::max<UINT>(1, h / 2);
            }
        }
        for (auto* dir : {&fwd_, &bwd_})
            for (auto& s : *dir) s.final = &s.dense;   // stable addresses only after the vectors are filled
        prevFwd_ = gpu.MakeTex(g.procW, g.procH, DXGI_FORMAT_R16G16B16A16_FLOAT, false, "motion.temporal");
        havePrev_ = false;
    }

    void Analyze(Gpu& gpu, const FrameSlot& a, const FrameSlot& b, const MotionOutput* seeds) override {
        Coarse(gpu, a, b, fwd_.back());
        Coarse(gpu, b, a, bwd_.back());
        Estimate(gpu, a, b, fwd_, bwd_.back().coarse, havePrev_ && prof_.temporalCandidate ? &prevFwd_ : nullptr, seeds ? &seeds->fwd : nullptr);
        Estimate(gpu, b, a, bwd_, fwd_.back().coarse, nullptr, seeds ? &seeds->bwd : nullptr);
        gpu.Ctx()->CopyResource(prevFwd_.tex.Get(), fwd_[0].final->tex.Get());
        havePrev_ = true;
    }

    MotionOutput Output() const override { return {{fwd_[0].final, 1}, {bwd_[0].final, 1}}; }

    void Reset() override { havePrev_ = false; }

private:
    Params Base() const {
        Params p{};
        p.capSize[0] = geo_.capW; p.capSize[1] = geo_.capH;
        p.procSize[0] = geo_.procW; p.procSize[1] = geo_.procH;
        p.costSigma = 0.05f;
        p.hdr = geo_.hdr ? 1u : 0u;
        p.alpha = 0.03f;
        p.misc[0] = 0.05f;   // edge sigma of the smoothness weights
        return p;
    }

    // Coarsest level: integer full search per patch, one thread group per patch.
    void Coarse(Gpu& gpu, const FrameSlot& src, const FrameSlot& dst, LevelSet& s) {
        const int l = int(fwd_.size()) - 1;
        Params p = Base();
        p.lvlSize[0] = src.pyr[l].w; p.lvlSize[1] = src.pyr[l].h;
        p.gridSize[0] = s.patch.w; p.gridSize[1] = s.patch.h;
        p.blockSize = kPatch;
        p.stride = stride_;
        p.radius = kCoarseRadius;
        gpu.Run("sb2_flow_coarse", p, {src.pyr[l].srv.Get(), dst.pyr[l].srv.Get()}, {s.coarse.uav.Get()}, s.patch.w, s.patch.h);
    }

    void Estimate(Gpu& gpu, const FrameSlot& src, const FrameSlot& dst, std::vector<LevelSet>& L, const Tex& otherCoarse,
                  const Tex* temporal, const Field* seed) {
        const int n = int(L.size());
        for (int l = n - 1; l >= 0; --l) {
            LevelSet& s = L[l];
            Params p = Base();
            const UINT w = src.pyr[l].w, h = src.pyr[l].h;
            p.lvlSize[0] = w; p.lvlSize[1] = h;
            p.gridSize[0] = s.patch.w; p.gridSize[1] = s.patch.h;
            p.blockSize = kPatch;
            p.stride = stride_;
            p.iters = UINT(prof_.lkIters);
            p.level = UINT(l);
            const bool coarsest = l == n - 1;
            p.flags = (l < n - 1 ? F_PARENT : 0) | (temporal ? F_TEMPORAL : 0) | (seed ? F_BLOCK : 0) | (coarsest ? F_COARSE : 0);
            p.misc[1] = seed ? seed->cell : 1.f;
            ID3D11ShaderResourceView* parent = l < n - 1 ? L[l + 1].final->srv.Get() : nullptr;
            gpu.Run("sb2_flow_patch", p,
                    {src.pyr[l].srv.Get(), dst.pyr[l].srv.Get(), parent, temporal ? temporal->srv.Get() : nullptr,
                     seed ? seed->tex->srv.Get() : nullptr, coarsest ? s.coarse.srv.Get() : nullptr,
                     coarsest ? otherCoarse.srv.Get() : nullptr},
                    {s.patch.uav.Get()}, Gpu::Groups(s.patch.w), Gpu::Groups(s.patch.h));
            gpu.Run("sb2_flow_densify", p, {src.pyr[l].srv.Get(), dst.pyr[l].srv.Get(), s.patch.srv.Get()},
                    {s.dense.uav.Get()}, Gpu::Groups(w), Gpu::Groups(h));
            const Tex* cur = &s.dense;
            for (int i = 0; i < prof_.smoothIters; ++i) {
                const Tex* out = (i % 2 == 0) ? &s.ping : &s.pong;
                gpu.Run("sb2_flow_smooth", p, {cur->srv.Get(), s.dense.srv.Get(), src.pyr[l].srv.Get(), dst.pyr[l].srv.Get()},
                        {out->uav.Get()}, Gpu::Groups(w), Gpu::Groups(h));
                cur = out;
            }
            s.final = cur;
        }
    }

    Geometry geo_;
    ModeProfile prof_;
    std::vector<LevelSet> fwd_, bwd_;
    Tex prevFwd_;
    UINT stride_ = 4;
    bool havePrev_ = false;
};

}  // namespace

std::unique_ptr<ISbMotion> MakeFlowMotion() { return std::make_unique<FlowMotion>(); }

}  // namespace sbfe2
