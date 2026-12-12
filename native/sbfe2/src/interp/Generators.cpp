// Generation at a fixed phase: A (blend), B / C (single hypothesis), G (synthesis), D (prediction).
#include "../core/Interfaces.h"

namespace sbfe2 {

namespace {

class Generator final : public ISbGenerator {
public:
    void Configure(const Geometry& g, const ModeProfile& p) override {
        geo_ = g;
        prof_ = p;
        stem_ = p.variant == Variant::Blend ? "sb2_blend" : p.variant == Variant::Extrapolate ? "sb2_extrap"
              : p.synth ? "sb2_synth" : "sb2_interp";
        if (g.hdr) stem_ += "__SB_OUT_FLOAT";
    }
    void Generate(Gpu& gpu, const GenContext& c, float phase, const Tex& out) override {
        Params p{};
        p.capSize[0] = geo_.capW; p.capSize[1] = geo_.capH;
        p.procSize[0] = geo_.procW; p.procSize[1] = geo_.procH;
        p.hdr = geo_.hdr ? 1u : 0u;
        p.phase = phase;
        p.fpIters = UINT(prof_.fpIters);
        ID3D11ShaderResourceView *f = nullptr, *b = nullptr;
        if (c.motion.fwd.tex) {
            f = c.motion.fwd.tex->srv.Get();
            b = c.motion.bwd.tex->srv.Get();
            p.fieldUv[0] = 1.0f / (c.motion.fwd.cell * float(c.motion.fwd.tex->w));
            p.fieldUv[1] = 1.0f / (c.motion.fwd.cell * float(c.motion.fwd.tex->h));
        }
        const UINT gx = Gpu::Groups(geo_.capW), gy = Gpu::Groups(geo_.capH);
        ID3D11ShaderResourceView *ca = c.a->color.srv.Get(), *cb = c.b->color.srv.Get();
        if (prof_.variant == Variant::Blend) {
            gpu.Run(stem_, p, {ca, cb}, {out.uav.Get()}, gx, gy);
        } else if (prof_.variant == Variant::Extrapolate) {
            p.alpha = prof_.accelDamping;
            p.flags = c.bwdPrev ? F_TEMPORAL : 0;
            gpu.Run(stem_, p, {cb, b, c.bwdPrev}, {out.uav.Get()}, gx, gy);
        } else {
            p.flags = (c.hold ? F_HOLD : 0) | (prof_.neighbours ? F_HYPO : 0);
            p.misc[0] = 0.002f;   // score floor
            p.misc[1] = 0.05f;    // confidence floor
            p.misc[2] = 8.0f;     // neighbour distance (proc px)
            p.misc[3] = 0.0012f;  // same in both frames: the newer one is copied
            gpu.Run(stem_, p, {ca, cb, f, b, c.a->pyr[0].srv.Get(), c.b->pyr[0].srv.Get(), c.hold}, {out.uav.Get()}, gx, gy);
        }
    }

private:
    Geometry geo_;
    ModeProfile prof_;
    std::string stem_;
};

}  // namespace

std::unique_ptr<ISbGenerator> MakeGenerator(const ModeProfile&) { return std::make_unique<Generator>(); }

}  // namespace sbfe2
