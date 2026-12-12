// SystemBoost FrameGen - notices when the capture stops delivering the game's picture.
// Header-only, no Windows dependencies (tests/capture_watch_test.cpp).
//
// The overlay covers the game, so with no new frames its last picture stays there: a game that runs on looks
// frozen. But no new frames is also what a still game (menu, pause, loading) looks like: Windows hands over a frame
// only when something changed. How the two are told apart:
//   - the capture itself says it cannot deliver (ICapture::Broken): lost, after kLostSec without a frame.
//   - window capture says nothing: a second capture of the same window is opened (Probe). A new capture starts with
//     the window's present picture even when nothing moves, so an answer means the capture works and the game is
//     still, and the overlay stays as it is. No answer: the overlay goes, without a message, since nothing proves a
//     fault and the real game is underneath.
//   - screen capture (DXGI) cannot be probed and needs no probe: while it is open, no news means nothing changed.
// Frames coming back end it (onFrame).
#pragma once
#include <algorithm>

namespace sbfg {

class CaptureWatch {
public:
    enum class Do {
        Nothing,
        Probe,       // open a second capture and report its answer with onProbe
        HideQuiet,   // hide the overlay, say nothing
        HideLost,    // hide the overlay (or it is hidden already) and tell the app
    };

    static constexpr double kQuietSec = 1.0;    // no frame this long: ask
    static constexpr double kLostSec = 1.0;     // the capture says it is broken for this long: believe it
    static constexpr double kAnswerSec = 0.7;   // a probe answers within this time or not at all
    static constexpr double kAgainSec = 5.0;    // between probes while hidden
    static constexpr double kMaxAskSec = 30.0;  // between probes while the game stands still: 2, 4, 8 .. this

    // The overlay starts (again): nothing from before counts.
    void start(double now) {
        last_ = now;
        nextAsk_ = now + kQuietSec;
        gap_ = kQuietSec;
        asking_ = hidden_ = told_ = false;
    }

    // A new frame of the game. True = the overlay was hidden and may come back.
    bool onFrame(double now) {
        const bool back = hidden_;
        start(now);
        return back;
    }

    // The probe's answer. False: it could not even be opened, or failed.
    void onProbe(double now, bool alive) {
        if (!asking_) return;
        asking_ = false;
        if (alive) {
            gap_ = std::min(gap_ * 2, kMaxAskSec);
            nextAsk_ = now + (hidden_ ? kAgainSec : gap_);
        } else {
            failed_ = true;
        }
    }
    bool asking() const { return asking_; }
    bool hidden() const { return hidden_; }

    // Every pass of the main loop. broken: ICapture::Broken; canProbe: ICapture::CanProbe.
    Do update(double now, bool broken, bool canProbe) {
        const bool refused = failed_;   // the window cannot be captured any more: as good as broken
        failed_ = false;
        const bool unanswered = asking_ && now - askedAt_ >= kAnswerSec;
        if (unanswered) asking_ = false;
        if (refused || unanswered) {
            nextAsk_ = now + kAgainSec;
            return hide(refused || broken);
        }
        if (asking_) return Do::Nothing;
        if (!canProbe) return broken && now - last_ >= kLostSec ? hide(true) : Do::Nothing;
        if (now < nextAsk_ || now - last_ < kQuietSec) return Do::Nothing;
        asking_ = true;
        askedAt_ = now;
        return Do::Probe;
    }

private:
    Do hide(bool lost) {
        const bool tell = lost && !told_;
        const bool first = !hidden_;
        hidden_ = true;
        told_ = told_ || lost;
        return tell ? Do::HideLost : first ? Do::HideQuiet : Do::Nothing;
    }

    double last_ = 0, nextAsk_ = 0, askedAt_ = 0, gap_ = kQuietSec;
    bool asking_ = false, failed_ = false, hidden_ = false, told_ = false;
};

// Copies between two GPUs that did not finish in time. One slow copy costs one frame; only when none has finished
// for kGiveUpSec is the copy path taken for dead (the engine ends with an error then).
class SlowCopies {
public:
    static constexpr double kGiveUpSec = 2.0;
    void done() { since_ = -1; }
    // A copy that started at t0 ran out of time at now. True = give up.
    bool late(double t0, double now) {
        if (since_ < 0) since_ = t0;
        return now - since_ >= kGiveUpSec;
    }

private:
    double since_ = -1;
};

}  // namespace sbfg
