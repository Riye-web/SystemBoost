#include "Engine.h"
#include <algorithm>

namespace sbfe2 {

namespace {
constexpr UINT kTile = 16;   // regional mismatch tile (proc px)
constexpr DXGI_FORMAT kF4 = DXGI_FORMAT_R16G16B16A16_FLOAT;
}

Engine::Engine(Gpu& gpu) : gpu_(gpu) {}

DXGI_FORMAT Engine::OutputFormat(DXGI_FORMAT f) {
    switch (f) {
        case DXGI_FORMAT_R16G16B16A16_FLOAT: return DXGI_FORMAT_R16G16B16A16_FLOAT;
        case DXGI_FORMAT_R10G10B10A2_UNORM: return DXGI_FORMAT_R10G10B10A2_UNORM;
        default: return DXGI_FORMAT_R8G8B8A8_UNORM;
    }
}

void Engine::Configure(UINT w, UINT h, DXGI_FORMAT fmt, const ModeProfile& prof, int multiplier) {
    const bool keep = cur_ >= 0 && w == geo_.capW && h == geo_.capH && fmt == geo_.frameFmt;
    prof_ = prof;
    geo_.capW = w; geo_.capH = h;
    geo_.frameFmt = fmt;
    geo_.hdr = fmt == DXGI_FORMAT_R16G16B16A16_FLOAT;
    const UINT pf = UINT(std::max(1, prof.procFactor));
    geo_.procW = std::max<UINT>(32, w / pf);
    geo_.procH = std::max<UINT>(32, h / pf);
    gpu_.ResetTracking("engine.");
    gpu_.ResetTracking("motion.");

    // pyramid: analysis size, halved while the next level stays >= 32 x 16
    std::vector<std::pair<UINT, UINT>> sizes{{geo_.procW, geo_.procH}};
    while (sizes.back().first / 2 >= 32 && sizes.back().second / 2 >= 16)
        sizes.push_back({sizes.back().first / 2, sizes.back().second / 2});
    for (auto& s : slots_) {
        if (!keep) s.color = gpu_.MakeTex(w, h, fmt, false, "engine.frame");
        s.pyr.clear();
        for (auto& z : sizes) s.pyr.push_back(gpu_.MakeTex(z.first, z.second, DXGI_FORMAT_R16_FLOAT, true, "engine.pyr"));
    }

    // block matching stops where blocks would be too few; dense flow goes coarser
    const int flowLevels = int(sizes.size());
    int blockLevels = 1;
    while (blockLevels < int(sizes.size()) && sizes[blockLevels].first >= 64) ++blockLevels;
    block_.reset();
    flow_.reset();
    if (prof.useBlock) { block_ = MakeBlockMotion(); block_->Configure(gpu_, geo_, prof, blockLevels); }
    if (prof.useFlow) { flow_ = MakeFlowMotion(); flow_->Configure(gpu_, geo_, prof, flowLevels); }
    gen_ = MakeGenerator(prof);
    gen_->Configure(geo_, prof);

    fuseF_ = fuseB_ = confF_ = confB_ = prevConfB_ = tileF_ = tileB_ = hold_ = {};
    if (block_ || flow_) {
        UINT gw = geo_.procW, gh = geo_.procH;
        if (prof.fuse) {
            fuseF_ = gpu_.MakeTex(gw, gh, kF4, true, "engine.fuse");
            fuseB_ = gpu_.MakeTex(gw, gh, kF4, true, "engine.fuse");
        } else {
            const MotionOutput m = flow_ ? flow_->Output() : block_->Output();
            gw = m.fwd.tex->w; gh = m.fwd.tex->h;
        }
        confF_ = gpu_.MakeTex(gw, gh, kF4, true, "engine.conf");
        confB_ = gpu_.MakeTex(gw, gh, kF4, true, "engine.conf");
        if (prof.variant == Variant::Extrapolate) prevConfB_ = gpu_.MakeTex(gw, gh, kF4, false, "engine.conf");
        if (prof.regionHold) {
            const UINT tw = (geo_.procW + kTile - 1) / kTile, th = (geo_.procH + kTile - 1) / kTile;
            tileF_ = gpu_.MakeTex(tw, th, DXGI_FORMAT_R16G16_FLOAT, true, "engine.tile");
            tileB_ = gpu_.MakeTex(tw, th, DXGI_FORMAT_R16G16_FLOAT, true, "engine.tile");
            hold_ = gpu_.MakeTex(tw, th, DXGI_FORMAT_R16_FLOAT, true, "engine.tile");
        }
    }
    const size_t outs = size_t(std::max(1, multiplier - 1)) * kBatches;
    if (!keep || outs != out_.size()) {
        out_.clear();
        for (size_t i = 0; i < outs; ++i) out_.push_back(gpu_.MakeTex(w, h, OutputFormat(fmt), true, "engine.out"));
        outPos_ = 0;
    }
    mul_ = multiplier;
    havePrevB_ = false;
    if (keep) BuildPyramid(slots_[size_t(cur_)]);   // the last source frame stays the next one's predecessor
    else Reset();
}

void Engine::Reset() {
    seq_.Reset();
    cur_ = -1;
    havePrevB_ = false;
    if (block_) block_->Reset();
    if (flow_) flow_->Reset();
}

uint64_t Engine::VramBytes() const {
    return gpu_.TrackedBytes("engine.") + gpu_.TrackedBytes("motion.");
}

Params Engine::Base() const {
    Params p{};
    p.capSize[0] = geo_.capW; p.capSize[1] = geo_.capH;
    p.procSize[0] = geo_.procW; p.procSize[1] = geo_.procH;
    p.hdr = geo_.hdr ? 1u : 0u;
    p.costSigma = 0.05f;
    return p;
}

void Engine::BuildPyramid(FrameSlot& s) {
    Params p = Base();
    gpu_.Run("sb2_luma", p, {s.color.srv.Get()}, {s.pyr[0].uav.Get()}, Gpu::Groups(geo_.procW), Gpu::Groups(geo_.procH));
    for (size_t l = 1; l < s.pyr.size(); ++l) {
        p.lvlSize[0] = s.pyr[l].w; p.lvlSize[1] = s.pyr[l].h;
        gpu_.Run("sb2_down2", p, {s.pyr[l - 1].srv.Get()}, {s.pyr[l].uav.Get()}, Gpu::Groups(s.pyr[l].w), Gpu::Groups(s.pyr[l].h));
    }
}

void Engine::Analyze(const FrameSlot& a, const FrameSlot& b, GenContext& c) {
    if (!block_ && !flow_) return;
    MotionOutput blk{}, flw{};
    if (block_) { block_->Analyze(gpu_, a, b, nullptr); blk = block_->Output(); }
    if (flow_) { flow_->Analyze(gpu_, a, b, block_ && prof_.blockSeedsFlow ? &blk : nullptr); flw = flow_->Output(); }
    MotionOutput m = flow_ ? flw : blk;
    const UINT gx = Gpu::Groups(geo_.procW), gy = Gpu::Groups(geo_.procH);

    if (prof_.fuse) {
        Params p = Base();
        p.lam = 0.002f;        // advantage of the dense flow
        p.zeroBias = 0.001f;
        p.flags = (flow_ ? F_FLOW : 0) | (block_ ? F_BLOCK : 0);
        auto fuse = [&](const FrameSlot& s, const FrameSlot& d, const Field& f, const Field& k, const Tex& out) {
            if (block_) { p.gridSize[0] = k.tex->w; p.gridSize[1] = k.tex->h; p.blockSize = UINT(k.cell); }
            gpu_.Run("sb2_fuse", p, {s.pyr[0].srv.Get(), d.pyr[0].srv.Get(), flow_ ? f.tex->srv.Get() : nullptr,
                                     block_ ? k.tex->srv.Get() : nullptr}, {out.uav.Get()}, gx, gy);
        };
        fuse(a, b, flw.fwd, blk.fwd, fuseF_);
        fuse(b, a, flw.bwd, blk.bwd, fuseB_);
        m.fwd = {&fuseF_, 1};
        m.bwd = {&fuseB_, 1};
    }

    if (havePrevB_ && prevConfB_) { gpu_.Ctx()->CopyResource(prevConfB_.tex.Get(), confB_.tex.Get()); c.bwdPrev = prevConfB_.srv.Get(); }
    {
        Params p = Base();
        p.gridSize[0] = m.fwd.tex->w; p.gridSize[1] = m.fwd.tex->h;
        p.blockSize = UINT(m.fwd.cell);
        p.fbSigma = 0.75f;
        p.fbSigmaK = 0.10f;
        const UINT cx = Gpu::Groups(m.fwd.tex->w), cy = Gpu::Groups(m.fwd.tex->h);
        gpu_.Run("sb2_fb_conf", p, {m.fwd.tex->srv.Get(), m.bwd.tex->srv.Get()}, {confF_.uav.Get()}, cx, cy);
        gpu_.Run("sb2_fb_conf", p, {m.bwd.tex->srv.Get(), m.fwd.tex->srv.Get()}, {confB_.uav.Get()}, cx, cy);
    }
    havePrevB_ = true;
    c.motion.fwd = {&confF_, m.fwd.cell};
    c.motion.bwd = {&confB_, m.bwd.cell};

    if (prof_.regionHold) {
        Params p = Base();
        p.gridSize[0] = hold_.w; p.gridSize[1] = hold_.h;
        p.blockSize = kTile;
        p.fieldUv[0] = 1.f / (m.fwd.cell * float(confF_.w));
        p.fieldUv[1] = 1.f / (m.fwd.cell * float(confF_.h));
        const UINT tx = Gpu::Groups(hold_.w), ty = Gpu::Groups(hold_.h);
        gpu_.Run("sb2_region", p, {a.pyr[0].srv.Get(), b.pyr[0].srv.Get(), confF_.srv.Get()}, {tileF_.uav.Get()}, tx, ty);
        gpu_.Run("sb2_region", p, {b.pyr[0].srv.Get(), a.pyr[0].srv.Get(), confB_.srv.Get()}, {tileB_.uav.Get()}, tx, ty);
        p.radius = std::max(2, int(hold_.w) / 8);
        p.misc[0] = 0.07f; p.misc[1] = 0.10f; p.misc[2] = 0.45f;
        gpu_.Run("sb2_region_blur", p, {tileF_.srv.Get(), tileB_.srv.Get()}, {hold_.uav.Get()}, tx, ty);
        c.hold = hold_.srv.Get();
    }
}

PairResult Engine::OnSourceFrame(ID3D11Texture2D* src, const D3D11_BOX* box, void (*onStage)(void*, int), void* ctx) {
    PairResult r;
    r.plan = seq_.OnArrival(mul_);
    const int prev = cur_;
    cur_ = (cur_ + 1) % kRealSlots;
    FrameSlot& b = slots_[size_t(cur_)];
    gpu_.Ctx()->CopySubresourceRegion(b.color.tex.Get(), 0, 0, 0, 0, src, 0, box);
    r.realSlot = cur_;

    int timer = timing_ ? gpu_.TimerBegin() : -1;
    BuildPyramid(b);
    GenContext c;
    if (r.plan.pair && !r.plan.phases.empty()) {
        c.a = &slots_[size_t(prev)];
        c.b = &b;
        Analyze(*c.a, b, c);
    }
    if (timer >= 0) { gpu_.TimerEnd(timer); r.analysisMs = gpu_.TimerResolveMs(timer); }
    if (onStage) onStage(ctx, 0);
    if (!r.plan.pair) return r;

    for (size_t k = 0; k < r.plan.phases.size(); ++k) {
        const int slot = outPos_;
        outPos_ = (outPos_ + 1) % int(out_.size());
        const int t = timing_ ? gpu_.TimerBegin() : -1;
        gen_->Generate(gpu_, c, r.plan.phases[k], out_[size_t(slot)]);
        if (t >= 0) { gpu_.TimerEnd(t); r.genMs.push_back(gpu_.TimerResolveMs(t)); }
        r.frames.push_back({int(k) + 1, r.plan.phases[k], slot});
        if (onStage) onStage(ctx, int(k) + 1);
    }
    return r;
}

}  // namespace sbfe2
