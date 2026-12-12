// SB Frame Pacing - output scheduler (pure, no Windows dependencies).
//
// A strict first-in first-out queue. A batch holds the finished frames of one source
// pair: the intermediates at the fixed phases k/M, then the real frame. The scheduler
// only spaces them in time: step = measured source interval / M. It has no input for
// the refresh rate, a vblank or any display time, never looks for "the frame that fits
// a time", and drops nothing: every submitted frame leaves the queue, in order.
//
//  - interval: median of the last source intervals; after a sustained change the
//    window restarts on the new ones.
//  - first due time of a batch = max(ready, last due + step). `ready` is the moment the
//    GPU reported the batch's first frame finished, measured, not predicted.
//  - catching up: when the queue runs behind (last due + step later than ready) the step
//    shrinks in proportion to how far, until it has caught up. Nothing is added to or
//    subtracted from a timestamp as a delay.
#pragma once
#include <algorithm>
#include <cstdint>
#include <deque>
#include <optional>
#include <vector>

namespace sbfe2 {

struct OutputEntry {
    uint64_t seq = 0;     // source frame this entry belongs to (the newer frame of its pair)
    int index = 0;        // 1..M-1 = intermediate k, M = the real frame
    int multiplier = 1;
    float phase = 1.f;    // k / M (1 = real frame)
    bool real = true;
    int slot = -1;        // the caller's texture
    double due = 0;       // hand to Present at or after this time
};

struct SchedulerConfig {
    int historySize = 7;       // intervals in the median window
    double catchUp = 0.5;      // share of the lag (in source intervals) taken off the step
    double minStepFactor = 0.4;
};

class OutputScheduler {
public:
    explicit OutputScheduler(const SchedulerConfig& c = {}) : cfg_(c) {}

    // A source frame arrived: only its spacing to the one before is used.
    void OnArrival(double arrival) {
        if (lastArrival_ >= 0 && arrival > lastArrival_) PushInterval(arrival - lastArrival_);
        lastArrival_ = arrival;
    }

    // Measured source interval (median window), 0 while unknown.
    double SourceInterval() const {
        if (hist_.empty()) return 0;
        std::vector<double> v(hist_.begin(), hist_.end());
        std::nth_element(v.begin(), v.begin() + v.size() / 2, v.end());
        return v[v.size() / 2];
    }

    // The frames of one source frame are finished on the GPU, in order, the real one last.
    void Submit(std::vector<OutputEntry> batch, double ready) {
        if (batch.empty()) return;
        const double I = SourceInterval();
        double step = I / double(batch.size());
        if (lastDue_ >= 0 && I > 0) {
            const double lag = lastDue_ + step - ready;
            if (lag > 0) step *= std::clamp(1.0 - cfg_.catchUp * lag / I, cfg_.minStepFactor, 1.0);
        }
        double t = lastDue_ >= 0 ? std::max(ready, lastDue_ + step) : ready;
        for (auto& e : batch) {
            e.due = t;
            q_.push_back(e);
            lastDue_ = t;
            t += step;
            ++submitted_;
        }
    }

    double NextDue() const { return q_.empty() ? -1.0 : q_.front().due; }
    size_t Pending() const { return q_.size(); }
    const OutputEntry* Front() const { return q_.empty() ? nullptr : &q_.front(); }

    // The front of the queue once its time has come. One entry per call, none skipped.
    std::optional<OutputEntry> Next(double now) {
        if (q_.empty() || q_.front().due > now) return std::nullopt;
        return Pop();
    }
    // The front of the queue regardless of its time (its texture is needed again).
    std::optional<OutputEntry> Pop() {
        if (q_.empty()) return std::nullopt;
        OutputEntry e = q_.front();
        q_.pop_front();
        ++shown_;
        return e;
    }

    void Clear() { q_.clear(); hist_.clear(); lastArrival_ = -1; lastDue_ = -1; }
    uint64_t Submitted() const { return submitted_; }
    uint64_t Shown() const { return shown_; }

private:
    void PushInterval(double v) {
        hist_.push_back(v);
        while (int(hist_.size()) > cfg_.historySize) hist_.pop_front();
        if (hist_.size() >= 4) {   // the last 3 all far from the median, same side: restart on them
            const double med = SourceInterval();
            const size_t n = hist_.size();
            int hi = 0, lo = 0;
            for (size_t i = n - 3; i < n; ++i) {
                if (hist_[i] > med * 1.3) ++hi;
                if (hist_[i] < med / 1.3) ++lo;
            }
            if (hi == 3 || lo == 3) hist_.erase(hist_.begin(), hist_.end() - 3);
        }
    }

    SchedulerConfig cfg_;
    std::deque<OutputEntry> q_;
    std::deque<double> hist_;
    double lastArrival_ = -1, lastDue_ = -1;
    uint64_t submitted_ = 0, shown_ = 0;
};

}  // namespace sbfe2
