"""Private source-only launcher: direct owned children; no action on import.
Root scenario owns absolute UTC/budget checks. No GUI-causality claim.
Usage: job=OwnedJob(); child=job.spawn(argv,cwd,env,log); child.wait(90)
Always call job.cleanup(fresh_absolute_receipt_path) in the root finally.
"""
import ctypes as C, ctypes.wintypes as W, datetime, json, os, subprocess, time
from pathlib import Path
class BASIC(C.Structure):
 _fields_=[('ProcessTime',C.c_longlong),('JobTime',C.c_longlong),('Flags',W.DWORD),('MinWS',C.c_size_t),('MaxWS',C.c_size_t),('ActiveLimit',W.DWORD),('Affinity',C.c_size_t),('Priority',W.DWORD),('Scheduling',W.DWORD)]
class IO(C.Structure):_fields_=[(n,C.c_ulonglong) for n in ['ReadOps','WriteOps','OtherOps','ReadBytes','WriteBytes','OtherBytes']]
class EXT(C.Structure):
 _fields_=[('Basic',BASIC),('Io',IO),('ProcessMemory',C.c_size_t),('JobMemory',C.c_size_t),('PeakProcessMemory',C.c_size_t),('PeakJobMemory',C.c_size_t)]
class ACCOUNT(C.Structure):
 _fields_=[('User',C.c_longlong),('Kernel',C.c_longlong),('PeriodUser',C.c_longlong),('PeriodKernel',C.c_longlong),('Faults',W.DWORD),('Total',W.DWORD),('Active',W.DWORD),('Terminated',W.DWORD)]
class STARTUP(C.Structure):
 _fields_=[('cb',W.DWORD),('reserved',W.LPWSTR),('desktop',W.LPWSTR),('title',W.LPWSTR),('x',W.DWORD),('y',W.DWORD),('xs',W.DWORD),('ys',W.DWORD),('xc',W.DWORD),('yc',W.DWORD),('fill',W.DWORD),('flags',W.DWORD),('show',W.WORD),('cb2',W.WORD),('reserved2',C.POINTER(C.c_byte)),('stdin',W.HANDLE),('stdout',W.HANDLE),('stderr',W.HANDLE)]
class PI(C.Structure):_fields_=[('process',W.HANDLE),('thread',W.HANDLE),('pid',W.DWORD),('tid',W.DWORD)]
def _api():
 k=C.WinDLL('kernel32',use_last_error=True)
 definitions={
 'CreateJobObjectW':([C.c_void_p,W.LPCWSTR],W.HANDLE),
 'SetInformationJobObject':([W.HANDLE,C.c_int,C.c_void_p,W.DWORD],W.BOOL),
 'AssignProcessToJobObject':([W.HANDLE,W.HANDLE],W.BOOL),
 'CreateProcessW':([W.LPCWSTR,W.LPWSTR,C.c_void_p,C.c_void_p,W.BOOL,W.DWORD,C.c_void_p,W.LPCWSTR,C.POINTER(STARTUP),C.POINTER(PI)],W.BOOL),
 'ResumeThread':([W.HANDLE],W.DWORD),'WaitForSingleObject':([W.HANDLE,W.DWORD],W.DWORD),
 'GetExitCodeProcess':([W.HANDLE,C.POINTER(W.DWORD)],W.BOOL),'TerminateProcess':([W.HANDLE,W.UINT],W.BOOL),
 'CloseHandle':([W.HANDLE],W.BOOL),'TerminateJobObject':([W.HANDLE,W.UINT],W.BOOL),
 'QueryInformationJobObject':([W.HANDLE,C.c_int,C.c_void_p,W.DWORD,C.c_void_p],W.BOOL)}
 for name,(args,result) in definitions.items():getattr(k,name).argtypes=args;getattr(k,name).restype=result
 return k
class Child:
 def __init__(self,k,handle,pid,argv):self._k=k;self._handle=handle;self.pid=pid;self.args=tuple(argv);self._exit=None
 def wait(self,timeout):
  seconds=float(timeout)
  if not 0<=seconds<=240:raise ValueError('Finite timeout [0,240] required')
  if self._exit is not None:return self._exit
  if self._handle is None:raise ValueError('Process handle closed')
  state=self._k.WaitForSingleObject(self._handle,int(seconds*1000))
  if state==258:raise subprocess.TimeoutExpired(self.args,timeout)
  if state!=0:raise C.WinError(C.get_last_error())
  code=W.DWORD()
  if not self._k.GetExitCodeProcess(self._handle,C.byref(code)):raise C.WinError(C.get_last_error())
  self._exit=code.value;return self._exit
 def poll(self):
  try:return self.wait(0)
  except subprocess.TimeoutExpired:return None
 def kill(self):
  if self.poll() is not None:return
  if not self._k.TerminateProcess(self._handle,125) and self.poll() is None:raise C.WinError(C.get_last_error())
 def close(self):
  if self._handle is not None:
   self.wait(0) # Refuse to discard the only process handle while it is still running.
   if not self._k.CloseHandle(self._handle):raise C.WinError(C.get_last_error())
   self._handle=None
class OwnedJob:
 def __init__(self):
  self.k=_api();self.children=[];self._receipt=None;self.handle=self.k.CreateJobObjectW(None,None)
  if not self.handle:raise C.WinError(C.get_last_error())
  limits=EXT();limits.Basic.Flags=0x2000
  if not self.k.SetInformationJobObject(self.handle,9,C.byref(limits),C.sizeof(limits)):
   error=C.WinError(C.get_last_error());self.k.CloseHandle(self.handle);self.handle=None;raise error
 def spawn(self,argv,cwd,env,stdout):
  if not self.handle or self._receipt is not None:raise ValueError('Job closed')
  argv=[str(a) for a in argv];cwd=str(cwd)
  if not argv or not os.path.isabs(argv[0]) or not os.path.isabs(cwd) or any('\0' in a for a in [*argv,cwd]):raise ValueError('Absolute executable/cwd and NUL-free arguments required')
  pairs=list(env.items())
  if any(not isinstance(n,str) or not n or '=' in n or '\0' in n or not isinstance(v,str) or '\0' in v for n,v in pairs):raise ValueError('Invalid Unicode environment')
  if len({n.upper() for n,v in pairs})!=len(pairs):raise ValueError('Ambiguous environment names')
  block=C.create_unicode_buffer('\0'.join(n+'='+v for n,v in sorted(pairs,key=lambda x:x[0].upper()))+'\0\0')
  command=C.create_unicode_buffer(subprocess.list2cmdline(argv));si=STARTUP();si.cb=C.sizeof(si);si.flags=0x100;pi=PI();created=False;assigned=False
  import msvcrt
  with open(os.devnull,'rb') as null:
   handles=[msvcrt.get_osfhandle(stdout.fileno()),msvcrt.get_osfhandle(null.fileno())];inherit=[os.get_handle_inheritable(h) for h in handles]
   try:
    for h in handles:os.set_handle_inheritable(h,True)
    si.stdin=handles[1];si.stdout=si.stderr=handles[0]
    if not self.k.CreateProcessW(argv[0],command,None,None,True,0x08000000|0x4|0x400,block,cwd,C.byref(si),C.byref(pi)):raise C.WinError(C.get_last_error())
    created=True
    if not self.k.AssignProcessToJobObject(self.handle,pi.process):raise C.WinError(C.get_last_error())
    assigned=True
    if self.k.ResumeThread(pi.thread)==0xffffffff:raise C.WinError(C.get_last_error())
    child=Child(self.k,pi.process,pi.pid,argv);self.children.append(child);pi.process=None;return child
   except BaseException:
    if created and pi.process:
     self.k.TerminateProcess(pi.process,125);state=self.k.WaitForSingleObject(pi.process,3000)
     if state!=0:
      # Assignment may have failed: keep this exact freshly created handle for cleanup.
      self.children.append(Child(self.k,pi.process,pi.pid,argv));pi.process=None
      raise RuntimeError('Fresh child termination not confirmed; owned handle retained')
    raise
   finally:
    if pi.thread:self.k.CloseHandle(pi.thread)
    if pi.process:self.k.CloseHandle(pi.process)
    for h,value in zip(handles,inherit):os.set_handle_inheritable(h,value)
 def cleanup(self,receipt_path=None):
  if self._receipt is not None:return self._receipt
  r={'ownedChildPids':[c.pid for c in self.children],'rootAssignedToJob':False,'cleanupStartedUtc':datetime.datetime.now(datetime.timezone.utc).isoformat(),'errors':[]}
  for child in self.children:
   try:child.kill() # Includes only a fresh child retained after an assignment failure.
   except Exception as error:r['errors'].append(repr(error))
  if self.handle:
   r['terminateOwnedJobSucceeded']=bool(self.k.TerminateJobObject(self.handle,125));account=ACCOUNT();until=time.monotonic()+3
   while True:
    valid=bool(self.k.QueryInformationJobObject(self.handle,1,C.byref(account),C.sizeof(account),None))
    if not valid or account.Active==0 or time.monotonic()>=until:break
    time.sleep(.025)
   r['queryValid']=valid;r['ownedProcessesAfterCleanup']=account.Active if valid else None
   r['jobCloseSucceeded']=bool(self.k.CloseHandle(self.handle));self.handle=None
  for child in self.children:
   try:child.close()
   except Exception as error:r['errors'].append(repr(error))
  r['cleanupEndedUtc']=datetime.datetime.now(datetime.timezone.utc).isoformat();r['passed']=r.get('terminateOwnedJobSucceeded') is True and r.get('queryValid') is True and r.get('ownedProcessesAfterCleanup')==0 and r.get('jobCloseSucceeded') is True and not r['errors'];self._receipt=r
  if receipt_path is not None:
   path=Path(receipt_path)
   if not path.is_absolute():raise ValueError('Absolute fresh cleanup receipt required')
   with path.open('x',encoding='utf-8') as output:json.dump(r,output,indent=2)
  return r

