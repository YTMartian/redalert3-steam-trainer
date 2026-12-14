#pragma once
#include <windows.h>

namespace highfps {
bool available();
int current();
bool zoom();
bool request(int fps, bool zoomEnabled);
void shutdown();

// The existing frame gate calls these on the simulation thread before vt+94.
extern volatile LONG pending;
extern void* alpha;
void __cdecl apply(unsigned char* engine);
}  // namespace highfps
