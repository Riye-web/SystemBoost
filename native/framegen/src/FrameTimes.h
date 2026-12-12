// SystemBoost FrameGen - frame intervals for the app's real-game measurement (--frame-times).
// Two lists per stats line: the game's frames as the capture saw them arrive, and the output frames
// this process handed to the screen. Both are gaps between timestamps on the same QPC clock. Nothing
// here comes from the game process: the capture's own timestamps and our own Present calls.
// A capture that returns several game frames at once (the loop polled late) gives their average gap
// for each of them; the total time stays exact, the spread inside that gap is not known.
// Header-only, no Windows dependencies.
#pragma once
#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <string>
#include <vector>

namespace sbfg {

class FrameTimes {
public:
    static constexpr size_t kMaxPerLine = 4000;   // 4000 fps for a whole second; more is cut and counted

    struct List {
        std::vector<double> ms;
        uint64_t dropped = 0;   // gaps left out because the line was full
        double last = -1;       // timestamp of the previous frame, -1 = none since the last break

        void add(double t, int frames) {
            if (frames < 1) frames = 1;
            if (last >= 0 && t > last) {
                const double gap = (t - last) * 1000.0 / frames;
                for (int i = 0; i < frames; ++i) {
                    if (ms.size() < kMaxPerLine) ms.push_back(gap);
                    else ++dropped;
                }
            }
            if (t > last) last = t;
        }
        void clear() { ms.clear(); dropped = 0; }
        void breakChain() { last = -1; }
    };

    // A frame of the game arrived (capture timestamp; `frames` = the game's frames it stands for).
    void onSource(double t, int frames) { src_.add(t, frames); }
    // An output frame with a new image was handed to the screen at t.
    void onOutput(double t) { out_.add(t, 1); }

    // The figures that belong to a stats window were thrown away (meter reset): so are these.
    void clear() { src_.clear(); out_.clear(); }
    // Time passed that is not measured (game behind another window, output stopped): the next frame
    // starts a new chain instead of making one long gap.
    void pause() { src_.breakChain(); out_.breakChain(); clear(); }
    void breakOutput() { out_.breakChain(); }

    const List& source() const { return src_; }
    const List& output() const { return out_; }

    // ,"srcMs":[..],"outMs":[..],"srcCut":n,"outCut":n  (appended to the stats line), then cleared.
    std::string takeJson() {
        std::string s;
        s.reserve(32 + (src_.ms.size() + out_.ms.size()) * 7);
        append(s, "srcMs", src_);
        append(s, "outMs", out_);
        char b[96];
        std::snprintf(b, sizeof b, ",\"srcCut\":%llu,\"outCut\":%llu", (unsigned long long)src_.dropped,
                      (unsigned long long)out_.dropped);
        s += b;
        clear();
        return s;
    }

private:
    static void append(std::string& s, const char* name, const List& l) {
        s += ",\"";
        s += name;
        s += "\":[";
        char b[32];
        for (size_t i = 0; i < l.ms.size(); ++i) {
            std::snprintf(b, sizeof b, i ? ",%.3f" : "%.3f", l.ms[i]);
            s += b;
        }
        s += ']';
    }

    List src_, out_;
};

}  // namespace sbfg
