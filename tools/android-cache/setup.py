from pathlib import Path
import urllib.request,concurrent.futures,zipfile,tarfile,hashlib,shutil,os
r=Path(os.environ.get('DRIVEBENCH_ANDROID_CACHE',str(Path.home()/'.cache/drivebench-android'))).expanduser().resolve();r.mkdir(parents=True,exist_ok=True)
items=[('jdk.tar.gz','https://aka.ms/download-jdk/microsoft-jdk-17.0.17-linux-x64.tar.gz'),('gradle.zip','https://downloads.gradle.org/distributions/gradle-8.11.1-bin.zip'),('platform.zip','https://dl.google.com/android/repository/platform-35_r02.zip'),('build-tools.zip','https://dl.google.com/android/repository/build-tools_r35_linux.zip')]
def get(item):
 name,url=item;p=r/name
 target={'jdk.tar.gz':r/'jdk-17.0.17+10/lib/modules','gradle.zip':r/'gradle-8.11.1/bin/gradle','platform.zip':r/'android-sdk/platforms/android-35/android.jar','build-tools.zip':r/'android-sdk/build-tools/35.0.0/aapt'}[name]
 if target.is_file() and (name!='jdk.tar.gz' or target.stat().st_size==130171772):
  print('Reuse',name,flush=True);return
 if not p.exists():
  with urllib.request.urlopen(url,timeout=180) as f:data=f.read()
  tmp=p.with_suffix('.download');tmp.write_bytes(data);tmp.replace(p)
 if name=='gradle.zip':assert hashlib.sha256(p.read_bytes()).hexdigest()=='f397b287023acdba1e9f6fc5ea72d22dd63669d59ed4a289a29b1a76eee151c6'
 if name=='jdk.tar.gz':
  with tarfile.open(p) as a:
   for m in a.getmembers():
    dest=r/m.name
    if m.isdir():dest.mkdir(parents=True,exist_ok=True)
    elif m.isfile():
     data=a.extractfile(m).read();assert len(data)==m.size
     dest.parent.mkdir(parents=True,exist_ok=True);tmp=dest.with_name(dest.name+'.verified');tmp.write_bytes(data);tmp.chmod(m.mode);tmp.replace(dest)
 else:
  dest=r if name=='gradle.zip' else r/('sdk-platform' if name=='platform.zip' else 'sdk-buildtools')
  with zipfile.ZipFile(p) as a:
   assert a.testzip() is None
   for m in a.infolist():
    if m.is_dir():continue
    f=dest/m.filename;f.parent.mkdir(parents=True,exist_ok=True);f.write_bytes(a.read(m));mode=m.external_attr>>16
    if mode:f.chmod(mode & 0o777)
  if name=='gradle.zip':(r/'gradle-8.11.1/bin/gradle').chmod(0o755)
  else:
   folder=next(x for x in dest.iterdir() if x.is_dir());final=r/'android-sdk'/('platforms/android-35' if name=='platform.zip' else 'build-tools/35.0.0');final.parent.mkdir(parents=True,exist_ok=True)
   if final.exists():shutil.rmtree(final)
   shutil.move(folder,final)
   if name=='build-tools.zip':
    for f in final.rglob('*'):
     if f.is_file() and f.suffix in ['','.sh']:f.chmod(0o755)
 print('Ready',name,p.stat().st_size,flush=True)
with concurrent.futures.ThreadPoolExecutor(max_workers=4) as ex:list(ex.map(get,items))
lic=r/'android-sdk/licenses';lic.mkdir(exist_ok=True)
(lic/'android-sdk-license').write_text('\n8933bad161af4178b1185d1a37fbf41ea5269c55\nd56f5187479451eabf01fb78af6dfcb131a6481e\n24333f8a63b6825ea9c5514f83c2829b004d1fee\n')
