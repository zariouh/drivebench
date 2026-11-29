from http.server import ThreadingHTTPServer,BaseHTTPRequestHandler
from pathlib import Path
import urllib.request,urllib.error,hashlib,threading,os
cache=Path(os.environ.get('DRIVEBENCH_ANDROID_CACHE',str(Path.home()/'.cache/drivebench-android')))/'maven-cache';cache.mkdir(exist_ok=True,parents=True)
gate=threading.Lock();locks={}
def url_for(tail):return ('https://dl.google.com/dl/android/maven2/' if tail.startswith(('com/android/','androidx/','com/google/testing/platform/')) else 'https://repo.maven.apache.org/maven2/')+tail
def fetch(url):
 p=cache/hashlib.sha256(url.encode()).hexdigest()
 with gate:lock=locks.setdefault(str(p),threading.Lock())
 with lock:
  if p.with_suffix('.missing').exists():raise urllib.error.HTTPError(url,404,'Not found',{},None)
  if not p.exists():
   try:
    with urllib.request.urlopen(url,timeout=90) as r:data=r.read()
    q=p.with_suffix('.tmp');q.write_bytes(data);q.replace(p)
   except urllib.error.HTTPError as e:
    if e.code==404:p.with_suffix('.missing').touch()
    raise
 return p
class Handler(BaseHTTPRequestHandler):
 def log_message(self,*a):pass
 def do_HEAD(self):self.get(False)
 def do_GET(self):self.get(True)
 def get(self,body):
  tail=self.path.lstrip('/')
  if '..' in tail.split('/') or '?' in tail or ('.gradle.plugin-' in tail and tail.endswith('.jar')):self.send_error(404);return
  try:
   p=fetch(url_for(tail));self.send_response(200);self.send_header('Content-Length',str(p.stat().st_size));self.end_headers()
   if body:
    with p.open('rb') as f:
     while b:=f.read(1024*1024):self.wfile.write(b)
  except urllib.error.HTTPError as e:self.send_error(e.code)
  except (BrokenPipeError,ConnectionResetError):pass
  except Exception as e:print(type(e).__name__,tail,flush=True);self.send_error(502)
server=ThreadingHTTPServer(('127.0.0.1',18768),Handler)
