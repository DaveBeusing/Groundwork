// Private diagnostic artifact. No product integration or installation.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <cor.h>
#include <corprof.h>
#include <cstdint>
#include <new>
#include <cstring>
#include <cwchar>

namespace {
constexpr DWORD LowMask=0x00800100, HighMask=0;
constexpr uint64_t Capacity=1024ull*1024;
constexpr GUID ProfilerClsid={0xe120cf51,0x483e,0x44e4,{0xb7,0x73,0x95,0x66,0xfa,0x2a,0x11,0x67}};
volatile LONG LiveObjects=0, ServerLocks=0;
#pragma pack(push,1)
struct EventRecord {uint64_t sequence,qpc,classId,size;uint32_t osTid;int32_t sizeHr;uint32_t committed,reserved;};
// All header/receipt fields are little-endian uint64_t. HRESULTs preserve low 32 bits.
struct Report {
 uint64_t magic,version,headerBytes,recordBytes,pid,maskLow,maskHigh,capacity;
 uint64_t claimed,stored,dropped,uncommitted,sizeHrFailures,qpcFailures,activeTimeout;
 uint64_t qpcFrequency,qpcStart,qpcStop,initializeSetHr,initializeGetHr,actualLow,actualHigh;
 uint64_t ignoredAfterStop,clean;
};
struct Completion {uint64_t magic,version,pid,fileBytes,stored,qpcStart,qpcStop,clean;};
#pragma pack(pop)
static_assert(sizeof(EventRecord)==48,"Unexpected record layout");
static_assert(sizeof(Report)==192,"Unexpected report layout");
static_assert(sizeof(Completion)==64,"Unexpected completion layout");
constexpr uint64_t ReportMagic=0x31434F4C4C415747ull; // GWALLOC1 bytes
constexpr uint64_t CompleteMagic=0x31454E4F44415747ull; // GWADONE1 bytes
uint64_t Hr(HRESULT h) noexcept {return static_cast<uint32_t>(h);}
LONG64 Read64(volatile LONG64* v) noexcept {return InterlockedCompareExchange64(v,0,0);}
bool WriteAll(HANDLE file,const void* source,uint64_t bytes) noexcept {
 const auto* p=static_cast<const unsigned char*>(source);
 while(bytes){DWORD count=static_cast<DWORD>(bytes>1024*1024?1024*1024:bytes),written=0;
  if(!WriteFile(file,p,count,&written,nullptr)||written!=count)return false;p+=written;bytes-=written;}
 return true;
}
class Profiler final:public ICorProfilerCallback2 {
 volatile LONG refs_=1,accept_=0,active_=0,shutdown_=0;
 volatile LONG64 claimed_=0,dropped_=0,sizeFailures_=0,qpcFailures_=0,ignored_=0;
 ICorProfilerInfo5* info_=nullptr;EventRecord* events_=nullptr;
 WCHAR output_[32768]{};Report report_{};
 bool ConfigurePath() noexcept {
  DWORD n=GetEnvironmentVariableW(L"GW_EXACT_ALLOC_OUTPUT",output_,32768);
  if(n<4||n>=32768-10||output_[1]!=L':'||output_[2]!=L'\\')return false;
  if(!((output_[0]>=L'A'&&output_[0]<=L'Z')||(output_[0]>=L'a'&&output_[0]<=L'z')))return false;
  // Ordinary absolute drive path only: no ADS, device/UNC path, or relative segments.
  for(DWORD i=2;i<n;i++)if(output_[i]==L':'||output_[i]==L'/')return false;
  WCHAR full[32768]{};DWORD len=GetFullPathNameW(output_,32768,full,nullptr);
  return len==n&&len<32768&&_wcsicmp(output_,full)==0;
 }
 bool Dump() noexcept {
  // Two CREATE_NEW artifacts: the sidecar exists only after a fully flushed, closed data file.
  HANDLE file=CreateFileW(output_,GENERIC_WRITE,0,nullptr,CREATE_NEW,FILE_ATTRIBUTE_NORMAL,nullptr);
  if(file==INVALID_HANDLE_VALUE)return false;
  bool ok=WriteAll(file,&report_,sizeof(report_))&&WriteAll(file,events_,report_.stored*sizeof(EventRecord));
  if(ok)ok=FlushFileBuffers(file)!=FALSE;
  if(!CloseHandle(file))ok=false;
  if(!ok||!report_.clean)return false;
  WCHAR marker[32768]{};size_t len=wcslen(output_);memcpy(marker,output_,len*sizeof(WCHAR));memcpy(marker+len,L".complete",10*sizeof(WCHAR));
  Completion receipt{CompleteMagic,1,report_.pid,sizeof(Report)+report_.stored*sizeof(EventRecord),report_.stored,report_.qpcStart,report_.qpcStop,1};
  file=CreateFileW(marker,GENERIC_WRITE,0,nullptr,CREATE_NEW,FILE_ATTRIBUTE_NORMAL,nullptr);
  if(file==INVALID_HANDLE_VALUE)return false;
  ok=WriteAll(file,&receipt,sizeof(receipt));if(ok)ok=FlushFileBuffers(file)!=FALSE;
  if(!CloseHandle(file))ok=false;
  return ok;
 }
 public:
 Profiler() noexcept {InterlockedIncrement(&LiveObjects);}
 ~Profiler(){if(info_)info_->Release();if(events_&&InterlockedCompareExchange(&active_,0,0)==0)VirtualFree(events_,0,MEM_RELEASE);InterlockedDecrement(&LiveObjects);}
 HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid,void** out) override {
  if(!out)return E_POINTER;*out=nullptr;
  if(iid==__uuidof(IUnknown)||iid==__uuidof(ICorProfilerCallback)||iid==__uuidof(ICorProfilerCallback2)){*out=static_cast<ICorProfilerCallback2*>(this);AddRef();return S_OK;}return E_NOINTERFACE;
 }
 ULONG STDMETHODCALLTYPE AddRef() override {return static_cast<ULONG>(InterlockedIncrement(&refs_));}
 ULONG STDMETHODCALLTYPE Release() override {LONG n=InterlockedDecrement(&refs_);if(!n)delete this;return static_cast<ULONG>(n);}
 HRESULT STDMETHODCALLTYPE Initialize(IUnknown* runtime) override {
  if(!runtime||!ConfigurePath())return E_INVALIDARG;
  HRESULT hr=runtime->QueryInterface(__uuidof(ICorProfilerInfo5),reinterpret_cast<void**>(&info_));if(FAILED(hr))return hr;
  events_=static_cast<EventRecord*>(VirtualAlloc(nullptr,Capacity*sizeof(EventRecord),MEM_COMMIT|MEM_RESERVE,PAGE_READWRITE));if(!events_)return E_OUTOFMEMORY;
  memset(events_,0,Capacity*sizeof(EventRecord)); // Prefault before notification coverage.
  LARGE_INTEGER freq{},start{};if(!QueryPerformanceFrequency(&freq)||!QueryPerformanceCounter(&start))return E_FAIL;GetCurrentThreadId();
  report_.magic=ReportMagic;report_.version=1;report_.headerBytes=sizeof(Report);report_.recordBytes=sizeof(EventRecord);report_.pid=GetCurrentProcessId();report_.maskLow=LowMask;report_.maskHigh=HighMask;report_.capacity=Capacity;report_.qpcFrequency=static_cast<uint64_t>(freq.QuadPart);report_.qpcStart=static_cast<uint64_t>(start.QuadPart);
  hr=info_->SetEventMask2(LowMask,HighMask);report_.initializeSetHr=Hr(hr);if(FAILED(hr))return hr;
  DWORD low=0,high=0;hr=info_->GetEventMask2(&low,&high);report_.initializeGetHr=Hr(hr);report_.actualLow=low;report_.actualHigh=high;
  if(FAILED(hr)||low!=LowMask||high!=HighMask)return FAILED(hr)?hr:E_UNEXPECTED;
  InterlockedExchange(&accept_,1);return S_OK;
 }
 HRESULT STDMETHODCALLTYPE ObjectAllocated(ObjectID object,ClassID type) override {
  InterlockedIncrement(&active_);
  if(!InterlockedCompareExchange(&accept_,0,0)){InterlockedIncrement64(&ignored_);InterlockedDecrement(&active_);return S_OK;}
  LONG64 index=InterlockedIncrement64(&claimed_)-1;
  if(static_cast<uint64_t>(index)>=Capacity){InterlockedIncrement64(&dropped_);InterlockedDecrement(&active_);return S_OK;}
  EventRecord& event=events_[index];event.sequence=static_cast<uint64_t>(index);event.osTid=GetCurrentThreadId();event.classId=static_cast<uint64_t>(type);
  LARGE_INTEGER stamp{};if(!QueryPerformanceCounter(&stamp))InterlockedIncrement64(&qpcFailures_);event.qpc=static_cast<uint64_t>(stamp.QuadPart);
  SIZE_T bytes=0;HRESULT hr=info_->GetObjectSize2(object,&bytes);event.size=static_cast<uint64_t>(bytes);event.sizeHr=static_cast<int32_t>(hr);
  if(FAILED(hr))InterlockedIncrement64(&sizeFailures_);
  InterlockedExchange(reinterpret_cast<volatile LONG*>(&event.committed),1);InterlockedDecrement(&active_);return S_OK;
 }
 HRESULT STDMETHODCALLTYPE Shutdown() override {
  if(InterlockedExchange(&shutdown_,1))return E_UNEXPECTED;
  InterlockedExchange(&accept_,0);LARGE_INTEGER stop{};if(!QueryPerformanceCounter(&stop))InterlockedIncrement64(&qpcFailures_);report_.qpcStop=static_cast<uint64_t>(stop.QuadPart);
  ULONGLONG deadline=GetTickCount64()+5000;while(InterlockedCompareExchange(&active_,0,0)!=0&&GetTickCount64()<deadline)Sleep(1);
  if(InterlockedCompareExchange(&active_,0,0)!=0){report_.activeTimeout=1;return E_ABORT;} // No concurrent buffer read/unmap.
  report_.claimed=static_cast<uint64_t>(Read64(&claimed_));report_.stored=report_.claimed<Capacity?report_.claimed:Capacity;report_.dropped=static_cast<uint64_t>(Read64(&dropped_));report_.sizeHrFailures=static_cast<uint64_t>(Read64(&sizeFailures_));report_.qpcFailures=static_cast<uint64_t>(Read64(&qpcFailures_));report_.ignoredAfterStop=static_cast<uint64_t>(Read64(&ignored_));
  for(uint64_t i=0;i<report_.stored;i++)if(InterlockedCompareExchange(reinterpret_cast<volatile LONG*>(&events_[i].committed),0,0)!=1)report_.uncommitted++;
  report_.clean=report_.dropped==0&&report_.uncommitted==0&&report_.sizeHrFailures==0&&report_.qpcFailures==0&&report_.qpcStop>=report_.qpcStart;
  return Dump()?S_OK:E_FAIL;
 }
#pragma warning(push)
#pragma warning(disable:4100)
#include "CallbackNoops.inc"
#pragma warning(pop)
};
class Factory final:public IClassFactory {
 volatile LONG refs_=1;
 public:
 Factory()noexcept{InterlockedIncrement(&LiveObjects);}~Factory(){InterlockedDecrement(&LiveObjects);}
 HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid,void** out)override{if(!out)return E_POINTER;*out=nullptr;if(iid==__uuidof(IUnknown)||iid==__uuidof(IClassFactory)){*out=static_cast<IClassFactory*>(this);AddRef();return S_OK;}return E_NOINTERFACE;}
 ULONG STDMETHODCALLTYPE AddRef()override{return static_cast<ULONG>(InterlockedIncrement(&refs_));}
 ULONG STDMETHODCALLTYPE Release()override{LONG n=InterlockedDecrement(&refs_);if(!n)delete this;return static_cast<ULONG>(n);}
 HRESULT STDMETHODCALLTYPE CreateInstance(IUnknown* outer,REFIID iid,void** out)override{if(!out)return E_POINTER;*out=nullptr;if(outer)return CLASS_E_NOAGGREGATION;auto* p=new(std::nothrow)Profiler();if(!p)return E_OUTOFMEMORY;HRESULT hr=p->QueryInterface(iid,out);p->Release();return hr;}
 HRESULT STDMETHODCALLTYPE LockServer(BOOL lock)override{if(lock)InterlockedIncrement(&ServerLocks);else {LONG old=InterlockedCompareExchange(&ServerLocks,0,0);do{if(old<=0)return E_UNEXPECTED;LONG seen=InterlockedCompareExchange(&ServerLocks,old-1,old);if(seen==old)break;old=seen;}while(true);}return S_OK;}
};
}
extern "C" HRESULT STDMETHODCALLTYPE DllGetClassObject(REFCLSID clsid,REFIID iid,void** out){if(!out)return E_POINTER;*out=nullptr;if(clsid!=ProfilerClsid)return CLASS_E_CLASSNOTAVAILABLE;auto* f=new(std::nothrow)Factory();if(!f)return E_OUTOFMEMORY;HRESULT hr=f->QueryInterface(iid,out);f->Release();return hr;}
extern "C" HRESULT STDMETHODCALLTYPE DllCanUnloadNow(){return InterlockedCompareExchange(&LiveObjects,0,0)==0&&InterlockedCompareExchange(&ServerLocks,0,0)==0?S_OK:S_FALSE;}
BOOL WINAPI DllMain(HINSTANCE,DWORD,LPVOID){return TRUE;}
