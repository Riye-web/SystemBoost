// SB Motion, variant B: multi-resolution block matching.
#include "../core/Interfaces.h"
#include <cmath>

namespace sbfe2 {

namespace {

class BlockMotion final : public ISbMotion {
public:
    void Configure(Gpu& gpu, const Geometry& g, const ModeProfile& p, int levels) override {
        geo_ = g;
        prof_ = p;
        bs_ = UINT(p.blockSize);
        fwdTmp_.clear(); fwd_.clear(); bwdTmp_.clear(); bwd_.clear();
        UINT w = g.procW, h = g.procH;
        for (int l = 0; l < levels; ++l) {
            UINT gw = (w + bs_ - 1) / bs_, gh = (h + bs_ - 1) / bs_;
            for (auto* v : {&fwdTmp_, &fwd_, &bwdTmp_, &bwd_})
                v->push_back(gpu.MakeTex(gw, gh, DXGI_FORMAT_R16G16B16A16_FLOAT, true, "motion.field"));
            sizes_.push_back({w, h});
            w = std::max<UINT>(1, w / 2); h = std::max<UINT>(1, h / 2);
        }
        prevFwd_ = gpu.MakeTex(fwd_[0].w, fwd_[0].h, DXGI_FORMAT_R16G16B16A16_FLOAT, false, "motion.temporal");
        if (p.variableBlocks) {
            const UINT sb = bs_ / 2;
            const UINT gw = (g.procW + sb - 1) / sb, gh = (g.procH + sb - 1) / sb;
            fwdSplit_ = gpu.MakeTex(gw, gh, DXGI_FORMAT_R16G16B16A16_FLOAT, true, "motion.split");
            bwdSplit_ = gpu.MakeTex(gw, gh, DXGI_FORMAT_R16G16B16A16_FLOAT, true, "motion.split");
        } else {
            fwdSplit_ = {}; bwdSplit_ = {};
        }
        if (!p.bidirectional)
            negBwd_ = gpu.MakeTex(Final(true).w, Final(true).h, DXGI_FORMAT_R16G16B16A16_FLOAT, true, "motion.neg");
        havePrev_ = false;
    }

    void Analyze(Gpu& gpu, const FrameSlot& a, const FrameSlot& b, const MotionOutput*) override {
        Search(gpu, a, b, fwdTmp_, fwd_, havePrev_ && prof_.temporalCandidate ? &prevFwd_ : nullptr);
        if (prof_.variableBlocks) Split(gpu, a, b, fwd_[0], fwdSplit_);
        if (prof_.bidirectional) {
            Search(gpu, b, a, bwdTmp_, bwd_, nullptr);
            if (prof_.variableBlocks) Split(gpu, b, a, bwd_[0], bwdSplit_);
        } else {
            const Tex& f = Final(true);
            Params p = Base();
            p.gridSize[0] = f.w; p.gridSize[1] = f.h;
            p.blockSize = CellSize();
            gpu.Run("sb2_fld_negate", p, {f.srv.Get()}, {negBwd_.uav.Get()}, Gpu::Groups(f.w), Gpu::Groups(f.h));
        }
        gpu.Ctx()->CopyResource(prevFwd_.tex.Get(), fwd_[0].tex.Get());
        havePrev_ = true;
    }

    MotionOutput Output() const override {
        MotionOutput m;
        m.fwd = {&Final(true), float(CellSize())};
        m.bwd = {prof_.bidirectional ? &Final(false) : &negBwd_, float(CellSize())};
        return m;
    }

    void Reset() override { havePrev_ = false; }

private:
    UINT CellSize() const { return prof_.variableBlocks ? bs_ / 2 : bs_; }
    const Tex& Final(bool fwd) const {
        if (prof_.variableBlocks) return fwd ? fwdSplit_ : bwdSplit_;
        return fwd ? fwd_[0] : bwd_[0];
    }

    Params Base() const {
        Params p{};
        p.capSize[0] = geo_.capW; p.capSize[1] = geo_.capH;
        p.procSize[0] = geo_.procW; p.procSize[1] = geo_.procH;
        p.lam = 0.004f; p.zeroBias = 0.002f;
        p.costSigma = 0.05f;
        p.hdr = geo_.hdr ? 1u : 0u;
        p.splitGain = 0.25f;
        p.blockSize = bs_;
        return p;
    }

    void Search(Gpu& gpu, const FrameSlot& src, const FrameSlot& dst, std::vector<Tex>& tmp, std::vector<Tex>& out,
                const Tex* temporal) {
        const int L = int(out.size());
        for (int l = L - 1; l >= 0; --l) {
            Params p = Base();
            p.lvlSize[0] = src.pyr[l].w; p.lvlSize[1] = src.pyr[l].h;
            p.gridSize[0] = out[l].w; p.gridSize[1] = out[l].h;
            if (l < L - 1) { p.parentSize[0] = out[l + 1].w; p.parentSize[1] = out[l + 1].h; }
            p.flags = (l == L - 1 ? F_COARSE : 0) | (l == 0 ? F_FINEST : 0) | (temporal ? F_TEMPORAL : 0);
            p.radius = prof_.searchRadius;
            p.iters = UINT(prof_.refineIters);
            p.level = UINT(l);
            ID3D11ShaderResourceView* parent = l < L - 1 ? out[l + 1].srv.Get() : nullptr;
            gpu.Run("sb2_blk_search", p,
                    {src.pyr[l].srv.Get(), dst.pyr[l].srv.Get(), parent, temporal ? temporal->srv.Get() : nullptr},
                    {tmp[l].uav.Get()}, Gpu::Groups(out[l].w), Gpu::Groups(out[l].h));
            gpu.Run("sb2_blk_median", p, {src.pyr[l].srv.Get(), dst.pyr[l].srv.Get(), tmp[l].srv.Get()},
                    {out[l].uav.Get()}, Gpu::Groups(out[l].w), Gpu::Groups(out[l].h));
        }
    }

    void Split(Gpu& gpu, const FrameSlot& src, const FrameSlot& dst, const Tex& in, const Tex& out) {
        Params p = Base();
        p.lvlSize[0] = src.pyr[0].w; p.lvlSize[1] = src.pyr[0].h;
        p.gridSize[0] = out.w; p.gridSize[1] = out.h;
        p.parentSize[0] = in.w; p.parentSize[1] = in.h;
        p.blockSize = bs_ / 2;
        gpu.Run("sb2_blk_split", p, {src.pyr[0].srv.Get(), dst.pyr[0].srv.Get(), in.srv.Get()}, {out.uav.Get()},
                Gpu::Groups(out.w), Gpu::Groups(out.h));
    }

    Geometry geo_;
    ModeProfile prof_;
    UINT bs_ = 8;
    std::vector<std::pair<UINT, UINT>> sizes_;
    std::vector<Tex> fwdTmp_, fwd_, bwdTmp_, bwd_;
    Tex fwdSplit_, bwdSplit_, negBwd_, prevFwd_;
    bool havePrev_ = false;
};

}  // namespace

std::unique_ptr<ISbMotion> MakeBlockMotion() { return std::make_unique<BlockMotion>(); }

}  // namespace sbfe2
