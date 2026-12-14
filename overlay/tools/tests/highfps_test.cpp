// Offline Win32 test for the Steam high-FPS adapter. No game process needed.
// Compile with /BASE:0x20000000 /DYNAMICBASE so the fixture can use 0x400000.
#include "../../src/highfps.cpp"
#include "../../src/time_control.cpp"
#include <cassert>

static bool is_ep1;
static uint32_t sync_call, sync_clock, schedule;
namespace game_api {
void log(const char*,...) {}
void set_status(const char*) {}
uint32_t module_base(){return is_ep1 ? 0 : 0x400000;}
uint32_t loaded_module(){return 0x400000;}
bool uprising_active(){return is_ep1;}
bool battle_clock(float*){return true;}
uint32_t battle_left_generation(){return 0;}
}
using namespace highfps;
static DWORD clock_ms=1000;
static DWORD WINAPI timer(){return clock_ms;}
static int ticks, subframes;
static float drawn;
static DWORD render_cost;
static unsigned char client[512], engine[512];
static uintptr_t cvt[48], evt[48];
static uint32_t __fastcall frame(void*){return 300;}
static void __fastcall step(void*,void*,int n){
  assert(n>=1 && n<=6);
  ticks+=n==1;
  ++subframes;
}
static void draw(bool pause){
  client[0xc4]=!pause;
  g_frozen=pause;
  __asm {
    push ebx
    push esi
    lea esi,engine
    xor ebx,ebx
    call frame_gate
    movss xmm0, [engine+60h]
    movss drawn,xmm0
    mov eax,render_cost
    add clock_ms,eax
    movzx esi,byte ptr [client+0c4h]
    mov eax,sync_call
    call eax
    mov edx,sync_clock
    mov [edx],eax
    lea esi,engine
    test bl,bl
    jnz skip
    mov eax,schedule
    call eax
  skip:
    pop esi
    pop ebx
  }
}
int main(int argc, char** argv){
  is_ep1=argc>1 && !std::strcmp(argv[1],"ep1");
  puts(is_ep1 ? "Uprising 1.0" : "RA3 1.12");
  const auto& va=selected();
  sync_call=is_ep1 ? 0x64a4c1 : 0x63db71;
  sync_clock=is_ep1 ? 0xcf8f08 : 0xce6528;
  schedule=is_ep1 ? 0x64e0a1 : 0x641691;
  const uint32_t end=is_ep1 ? 0x64e19f : 0x64178f;
  const uint32_t one=is_ep1 ? 0xbf1da4 : 0xbe61d0;
  const uint32_t rot=is_ep1 ? 0xbf220c : 0xbe6620;
  const uint32_t zoom_call=is_ep1 ? 0x639621 : 0x62b861;
  const uint32_t far_operand=is_ep1 ? 0x638167 : 0x62a3a7;
  const uint32_t stock_far=is_ep1 ? 0xc20ae8 : 0xc12a2c;
  const uint32_t fps_operand=is_ep1 ? 0x673dd9 : 0x6686f9;

  bool used[256]{};
  auto reserve=[&](uintptr_t addr){
    if(used[addr>>16])return;
    void* p=(void*)(addr & ~65535u);
    if (VirtualAlloc(p,65536,MEM_COMMIT|MEM_RESERVE,PAGE_READWRITE)!=p){
      printf("Test address occupied %p, retry\n",p);exit(77);
    }
    used[addr>>16]=true;
  };
  for(auto& s:va.sites){reserve(s.va);reserve(s.va+s.check-1);}
  for(auto a:{va.timer,one,va.client,va.logic}) reserve(a);
  for(auto& s:va.sites) std::memcpy((void*)s.va,s.original,s.check);
  field<int>(va.logic)=15;
  field<int>(va.cap)=30;
  field<float>(va.rate)=30.f;
  field<float>(va.ms)=1000.f/30;
  field<int>(va.msInt)=33;
  field<int>(va.halfRate)=15;
  field<float>(one)=1;
  field<float>(rot)=.1f;
  field<Byte*>(va.client)=client;
  field<Byte*>(va.engineSlot)=engine;
  cvt[0x74/4]=(uintptr_t)frame;
  evt[0x90/4]=(uintptr_t)step;
  *(uintptr_t**)client=cvt;
  *(uintptr_t**)engine=evt;
  *(int*)(engine+0x58)=6;
  // Model the time import and scheduler epilogue, without running game code.
  field<Byte>(va.timer)=0xe9;
  field<uintptr_t>(va.timer+1)=(uintptr_t)timer-(va.timer+5);
  field<Byte>(sync_call+16)=0xc3;
  field<Byte>(end)=0x5f;
  field<Byte>(end+1)=0xc3;
  field<Byte>((end+2))=0xc3;
  DWORD old;
  assert(VirtualProtect((void*)(sync_call & ~4095u),4096,PAGE_EXECUTE_READ,&old));
  assert(VirtualProtect((void*)(schedule & ~4095u),4096,PAGE_EXECUTE_READ,&old));
  assert(VirtualProtect((void*)(va.timer & ~4095u),4096,PAGE_EXECUTE_READ,&old));
  g_frame_resume=(void*)(end+2);
  g_render_slot=va.client;
  g_freeze_ready=true;
  field<Byte>(zoom_call)^=1;
  assert(request(60,true));apply(engine);
  assert(current()==30 && field<Byte>(schedule)==15);
  field<Byte>(zoom_call)^=1;
  assert(request(30,true));apply(engine);
  assert(zoom() && !alpha && current()==30 && field<Byte>(schedule)==15);
  using Clamp = float(__cdecl*)(float,float,float);
  auto clamp=reinterpret_cast<Clamp>(zoom_call+5+field<uint32_t>(zoom_call+1));
  assert(clamp(2500,100,300)==2500 && clamp(20,100,300)==20 && clamp(-1,100,300)==1);
  assert(request(30,false));apply(engine);
  assert(!zoom() && !alpha);
  for(int fps:{60,120}){
    ticks=subframes=0;
    assert(request(fps,false));
    draw(false);
    assert(!zoom() && field<uintptr_t>(far_operand)==stock_far);
    assert(request(fps,true));apply(engine);
    assert(current()==fps && zoom());
    assert(field<float>(field<uintptr_t>(far_operand))==16384.f);
    assert(field<int>(field<uintptr_t>(fps_operand))==fps);
    DWORD start=clock_ms;
    const DWORD sync=field<DWORD>(sync_clock);
    const auto initial=field<DWORD>(uintptr_t(block+kNOW30));
    int effects=0;
    float last=drawn, lo=10, hi=-10;
    int repeats=0;
    for(int n=1;n<=fps*10;n++){
      clock_ms=start+n*1000/fps;
      int previousTicks=ticks;
      render_cost=(n*7)%6;
      draw(false);
      assert(field<DWORD>(sync_clock)-sync==n*1000/fps);
      float position=previousTicks+drawn;
      float delta=position-last;
      last=position;
      if(delta<lo)lo=delta;
      if(delta>hi)hi=delta;
      if(delta<0.001f)++repeats;
      effects+=block[kSTEP30];
    }
    printf("Motion: %.4f..%.4f ticks/frame, %d repeated samples\n",lo,hi,repeats);
    assert(!repeats && lo>15.f/fps-.02f && hi<15.f/fps+.02f);
    render_cost=0;
    auto count=field<DWORD>(uintptr_t(block+kNOW30))-initial;
    printf("%d FPS: %d ticks / %d subframes / %u effects in 10 s\n",fps,ticks,subframes,count);
    fflush(stdout); assert(count==300 && effects==300 && ticks==150 && subframes==(fps==60?897:900));
    auto held=ticks;
    draw(true);
    float interp=*(float*)(engine+0x60);
    DWORD effect=field<DWORD>(uintptr_t(block+kNOW30));
    for(int n=0;n<500;n++){clock_ms+=10;draw(true);}
    assert(field<DWORD>(sync_clock)-sync==10000);
    assert(ticks==held && interp==*(float*)(engine+0x60));
    assert(field<DWORD>(uintptr_t(block+kNOW30))==effect);
    draw(false);
    assert(ticks==held);
    assert(request(fps,false));draw(false);
    assert(!zoom() && field<uintptr_t>(far_operand)==stock_far);
  }
  assert(request(120,true));apply(engine);
  assert(request(30,true));apply(engine);
  assert(zoom() && !alpha && clamp(2500,100,300)==2500);
  assert(request(30,false));apply(engine);
  assert(!alpha && current()==30);
  assert(field<float>(va.rate)==30.f && field<float>(va.ms)==1000.f/30);
  assert(field<int>(va.msInt)==33 && field<int>(va.halfRate)==15);
  assert(request(60,true));apply(engine);
  assert(current()==60 && zoom());
  highfps::shutdown();
  assert(current()==30 && !zoom() && !alpha);
  for(auto& s:va.sites) assert(!std::memcmp((void*)s.va,s.original,s.check));
  puts("PASS conflict, time freeze, independent zoom, all sites restored");
}
