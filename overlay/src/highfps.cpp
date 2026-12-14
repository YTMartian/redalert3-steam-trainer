// Steam 1.12 and Uprising 1.0 runtime adapter for Richard Jin / lemiqx High FPS (GPL v3).
// See third_party/highfps for the generator, original notice and license.
#include "highfps.h"

#include <cstdint>
#include <cstring>
#include <iterator>

#include "game_api.h"
#include "game_api_internal.h"

namespace highfps {
volatile LONG pending = 0;
void* alpha = nullptr;
namespace {
using Byte = unsigned char;
struct Site {
  uint32_t va;
  int check, size, fix;
  bool zoom;
  Byte original[16], at60[16], at120[16];
};
namespace retail {
#include "highfps_data.inc"
}
namespace ep1 {
#include "highfps_ep1.inc"
}

// The two builds share clock storage, offsets and relocation positions.
using namespace retail;
template <typename T, size_t N>
constexpr bool same(const T (&a)[N], const T (&b)[N]) {
  for (size_t i = 0; i < N; ++i)
    if (a[i] != b[i]) return false;
  return true;
}
static_assert(same(kRelocs, ep1::kRelocs) && same(kInit[0], ep1::kInit[0]) &&
              same(kInit[1], ep1::kInit[1]));
struct Layout {
  decltype(kSites)& sites;
  decltype(kCode)& code;
  uint32_t logic, cap, client, timer, rate, ms, msInt, halfRate, engineSlot;
};
constexpr Layout baseGame{retail::kSites, retail::kCode, 0xCB4098, 0xCB409C, 0xCE08F0, 0xB2AD40,
                          0xCE0DF0, 0xCE0DF4, 0xCE690C, 0xCE0AA0, 0xCE811C};
constexpr Layout uprising{ep1::kSites, ep1::kCode, 0xCC7160, 0xCC7164, 0xCF3298, 0xB36730,
                          0xCF37A0, 0xCF37A4, 0xCF930C, 0xCF3448, 0xCFAB1C};
const Layout& selected() { return game_api::uprising_active() ? uprising : baseGame; }

constexpr int kZoomBit = 256;
volatile LONG active = 30;
Byte* block = nullptr;
struct FrameSettings {
  float rate, ms;
  int msInt, halfRate;
};
FrameSettings original{};
constexpr size_t kPage = 4096;
static_assert(kALPHA_HOOK == kPage && sizeof(retail::kCode) <= kPage);

template <class T>
T& field(uintptr_t addr) {
  return *reinterpret_cast<T*>(addr);
}
void relocate(Byte* bytes, int fix) {
  if (!fix) return;
  auto* p = bytes + (fix > 0 ? fix : -fix) - 1;
  uint32_t value;
  std::memcpy(&value, p, 4);
  const auto base = reinterpret_cast<uint32_t>(block);
  value += fix > 0 ? base : 0u - base;
  std::memcpy(p, &value, 4);
}

bool prepare(const Layout& layout) {
  if (block) return true;
  block = static_cast<Byte*>(VirtualAlloc(nullptr, 2 * kPage, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE));
  if (!block) return false;
  std::memcpy(block, kInit[0], kPage);  // Zoom can be enabled before any FPS change.
  std::memcpy(block + kPage, layout.code, sizeof(layout.code));
  for (int fix : kRelocs) relocate(block, fix);
  DWORD old;
  if (!VirtualProtect(block + kPage, kPage, PAGE_EXECUTE_READ, &old)) {
    VirtualFree(block, 0, MEM_RELEASE);
    block = nullptr;
    return false;
  }
  FlushInstructionCache(GetCurrentProcess(), block + kPage, kPage);
  return true;
}

void bytes_for(const Site& site, int mode, Byte* out) {
  std::memcpy(out, site.original, site.check);
  if (site.zoom ? !(mode & kZoomBit) : (mode & 255) == 30) return;
  std::memcpy(out, (mode & 255) == 60 ? site.at60 : site.at120, site.size);
  relocate(out, site.fix);
}

// Check the entire selected set first. Obtain all page permissions before
// changing a single byte, including operands straddling a page boundary.
struct Pages {
  struct Page {
    void* addr;
    DWORD protection;
  };
  Page list[2 * std::size(retail::kSites)]{};
  int count = 0;
  bool open(uintptr_t va) {
    void* p = reinterpret_cast<void*>(va & ~(kPage - 1));
    for (int i = 0; i < count; ++i)
      if (list[i].addr == p) return true;
    DWORD old;
    if (!VirtualProtect(p, kPage, PAGE_EXECUTE_READWRITE, &old)) return false;
    list[count++] = {p, old};
    return true;
  }
  ~Pages() {
    for (int i = 0; i < count; ++i) {
      DWORD ignored;
      VirtualProtect(list[i].addr, kPage, list[i].protection, &ignored);
      FlushInstructionCache(GetCurrentProcess(), list[i].addr, kPage);
    }
  }
};

bool transition(int mode, Byte* engine) {
  const int before = active;
  if (before == mode) return true;
  const auto& layout = selected();
  if (!prepare(layout)) return false;
  const int fps = mode & 255;
  const int oldFps = before & 255;
  Byte next[std::size(layout.sites)][16]{};
  bool changed[std::size(layout.sites)]{};
  for (size_t i = 0; i < std::size(layout.sites); ++i) {
    const Site& site = layout.sites[i];
    if (site.zoom ? !((mode ^ before) & kZoomBit) : fps == oldFps) continue;
    Byte expected[16]{};
    bytes_for(site, before, expected);
    if (std::memcmp(reinterpret_cast<void*>(site.va), expected, site.check)) {
      game_api::log("fps: incompatible site %08X, no changes", site.va);
      return false;
    }
    bytes_for(site, mode, next[i]);
    changed[i] = std::memcmp(expected, next[i], site.size) != 0;
  }
  if (fps != oldFps && fps != 30 && (field<int>(layout.logic) != 15 || field<int>(layout.cap) != 30)) {
    game_api::log("fps: non-stock logic or update rate");
    return false;
  }
  Pages pages;
  for (size_t i = 0; i < std::size(layout.sites); ++i)
    if (changed[i]) {
      const Site& site = layout.sites[i];
      if (!pages.open(site.va) || !pages.open(site.va + site.size - 1)) return false;
    }
  // The reference installer runs before startup. Here the engine already
  // cached its frame length, limiter ratio and client frame number.
  if (oldFps == 30 && fps != 30) {
    auto* client = field<Byte*>(layout.client);
    if (!client || !engine) return false;
    using Frame = uint32_t(__thiscall*)(void*);
    auto get_frame = field<Frame>(*reinterpret_cast<uintptr_t*>(client) + 0x74);
    const uint32_t frame = get_frame(client);
    const uint32_t now = reinterpret_cast<DWORD(WINAPI*)()>(layout.timer)();
    original = {field<float>(layout.rate), field<float>(layout.ms), field<int>(layout.msInt),
                field<int>(layout.halfRate)};
    auto* sway = field<void*>(uintptr_t(block + kSW_TAB));
    std::memcpy(block, kInit[fps == 120], kPage);
    field<void*>(uintptr_t(block + kSW_TAB)) = sway;
    *reinterpret_cast<uint32_t*>(block + kCK_LAST) = now;
    *reinterpret_cast<uint32_t*>(block + kSY_LAST) = now;
    *reinterpret_cast<uint32_t*>(block + kNOW30) = frame;
    *reinterpret_cast<uint32_t*>(block + kNOW30C) = frame;
    *reinterpret_cast<uint32_t*>(block + kCLK) = uint32_t((uint64_t(frame) * 100 + 2) / 3);
  } else if (oldFps != fps && fps != 30) {
    // Preserve all live clocks and sway state across 60 <-> 120.
    for (size_t i = 0; i < kPage; i += 4)
      if (std::memcmp(kInit[0] + i, kInit[1] + i, 4)) std::memcpy(block + i, kInit[fps == 120] + i, 4);
  }
  for (size_t i = 0; i < std::size(layout.sites); ++i)
    if (changed[i]) std::memcpy(reinterpret_cast<void*>(layout.sites[i].va), next[i], layout.sites[i].size);
  if (fps != oldFps) {
    const FrameSettings settings =
        fps == 30 ? original
                  : FrameSettings{float(fps), 1000.f / fps, int(1000.f / fps + 0.5f), fps / 2};
    field<float>(layout.rate) = settings.rate;
    field<float>(layout.ms) = settings.ms;
    field<int>(layout.msInt) = settings.msInt;
    field<int>(layout.halfRate) = settings.halfRate;
    if (engine) {
      *reinterpret_cast<int*>(engine + 0x17C) = fps / 15;
      if (oldFps == 30 || fps == 30) {
        *reinterpret_cast<uint32_t*>(engine + 0x6C) = reinterpret_cast<DWORD(WINAPI*)()>(layout.timer)();
        *reinterpret_cast<uint32_t*>(engine + 0x68) = 0;
      }
    }
    alpha = fps == 30 ? nullptr : block + kALPHA_HOOK;
  }
  InterlockedExchange(&active, mode);
  game_api::log("fps: %d zoom=%d", fps, !!(mode & kZoomBit));
  return true;
}
}  // namespace

bool available() { return game_api::loaded_module() == 0x400000 && game_api::time_gate_ready(); }
int current() { return active & 255; }
bool zoom() { return (active & kZoomBit) != 0; }
bool request(int fps, bool zoomEnabled) {
  if (!available() || (fps != 30 && fps != 60 && fps != 120)) return false;
  InterlockedExchange(&pending, fps | (zoomEnabled ? kZoomBit : 0));
  return true;
}
void __cdecl apply(Byte* engine) {
  int mode = InterlockedExchange(&pending, 0);
  if (!mode) return;
  const bool zoomOnly = (mode & 255) == current();
  if (!transition(mode, engine))
    game_api::set_status(u8"帧率或缩放切换失败，请检查版本、其他帧率补丁及日志");
  else if (zoomOnly)
    game_api::set_status(zoom() ? u8"无限缩放已开启" : u8"无限缩放已关闭");
  else
    game_api::set_status((mode & 255) == 30 ? u8"已恢复原版帧率" : u8"已应用高帧率设置");
}
void shutdown() {
  InterlockedExchange(&pending, 0);
  if (active != 30) transition(30, field<Byte*>(selected().engineSlot));
  // An in-flight game call can still return into the detached RX page.
}
}  // namespace highfps
