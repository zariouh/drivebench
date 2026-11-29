from pathlib import Path
import urllib.request,urllib.error,hashlib,concurrent.futures,xml.etree.ElementTree as E,json,os
r=Path(os.environ.get('DRIVEBENCH_ANDROID_CACHE',str(Path.home()/'.cache/drivebench-android')))/'maven-cache';r.mkdir(exist_ok=True,parents=True)
def deps(data):
 out=[]
 try:
  if data.lstrip().startswith(b'{'):
   for v in json.loads(data).get('variants',[]):
    for x in v.get('dependencies',[]):out.append((x.get('group'),x.get('module'),x.get('version',{}).get('requires')))
  elif b'<project' in data[:250]:
   x=E.fromstring(data);ns={'m':'http://maven.apache.org/POM/4.0.0'};props={a.tag.split('}')[-1]:a.text for a in x.findall('m:properties/*',ns)}
   parent=x.find('m:parent',ns)
   if parent is not None:out.append(tuple(parent.findtext('m:'+k,namespaces=ns) for k in ['groupId','artifactId','version']))
   for d in x.findall('m:dependencies/m:dependency',ns):
    if d.findtext('m:scope',namespaces=ns) in ['test','provided','system'] or d.findtext('m:optional',namespaces=ns)=='true':continue
    v=d.findtext('m:version',namespaces=ns)
    if v:
     for k,val in props.items():v=v.replace('${'+k+'}',val or '')
    out.append((d.findtext('m:groupId',namespaces=ns),d.findtext('m:artifactId',namespaces=ns),v))
 except Exception:pass
 return [c for c in out if all(s and not any(k in s for k in '$[]()+,') for s in c)]
def get(url):
 p=r/hashlib.sha256(url.encode()).hexdigest()
 if p.exists():return p.read_bytes()
 if p.with_suffix('.missing').exists():return b''
 try:
  with urllib.request.urlopen(url,timeout=60) as f:b=f.read()
  t=p.with_suffix('.prefetch');t.write_bytes(b);t.replace(p);return b
 except urllib.error.HTTPError as e:
  if e.code==404:p.with_suffix('.missing').touch()
  return b''
 except Exception:return b''
def work(c):
 g,a,v=c;tail=g.replace('.','/')+'/'+a+'/'+v+'/'+a+'-'+v
 base='https://dl.google.com/dl/android/maven2/' if tail.startswith(('com/android/','androidx/','com/google/testing/platform/')) else 'https://repo.maven.apache.org/maven2/'
 p=get(base+tail+'.pom');m=get(base+tail+'.module')
 if p and b'<packaging>pom</packaging>' not in p:get(base+tail+'.aar' if b'<packaging>aar</packaging>' in p else base+tail+'.jar')
 return deps(p)+deps(m)
queue=[('com.android.tools.build','gradle','8.9.2'),('org.jetbrains.kotlin','kotlin-gradle-plugin','2.1.20'),('org.jetbrains.kotlin','kotlin-compiler-embeddable','2.1.20'),('androidx.activity','activity','1.10.1'),('androidx.camera','camera-camera2','1.4.2'),('androidx.camera','camera-lifecycle','1.4.2'),('androidx.camera','camera-view','1.4.2'),('com.google.zxing','core','3.5.4'),('junit','junit','4.13.2'),('com.android.tools.lint','lint-gradle','31.9.2'),('com.android.tools.lint','lint-checks','31.9.2')];seen=set()
with concurrent.futures.ThreadPoolExecutor(max_workers=12) as pool:
 running={}
 while queue or running:
  while queue and len(seen)<450:
   c=queue.pop(0)
   if c in seen:continue
   seen.add(c);running[pool.submit(work,c)]=c
  if not running:break
  done,_=concurrent.futures.wait(running,return_when=concurrent.futures.FIRST_COMPLETED)
  for f in done:running.pop(f);queue+=f.result()
  print('Completed',len(seen)-len(running),'coordinates',flush=True)
