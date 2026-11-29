import os,subprocess,sys,threading,time
from pathlib import Path
from urllib.parse import urlparse
import maven_proxy
r=Path(os.environ.get('DRIVEBENCH_ANDROID_CACHE',str(Path.home()/'.cache/drivebench-android'))).expanduser().resolve();r.mkdir(parents=True,exist_ok=True)
project=Path(__file__).resolve().parents[2]/'android'
assert (r/'jdk-17.0.17+10/lib/modules').stat().st_size==130171772
(project/'local.properties').write_text('sdk.dir='+str(r/'android-sdk')+'\n')
e=os.environ.copy();e.update(JAVA_HOME=str(r/'jdk-17.0.17+10'),ANDROID_HOME=str(r/'android-sdk'),ANDROID_USER_HOME=str(r/'android-user'),GRADLE_USER_HOME=str(r/'gradle-home'))
args=['--no-daemon','--console=plain','--max-workers=2','-I',str(Path(__file__).with_name('repos.gradle')),'-Dhttp.nonProxyHosts=localhost|127.*','-Dorg.gradle.jvmargs=-Xmx1536m -Djava.net.preferIPv4Stack=true -Djavax.net.ssl.trustStore=/etc/ssl/certs/java/cacerts']
for kind in ['http','https']:
 proxy=e.get(kind.upper()+'_PROXY') or e.get(kind+'_proxy')
 if proxy:
  u=urlparse(proxy);args.extend([f'-D{kind}.proxyHost={u.hostname}',f'-D{kind}.proxyPort={u.port or 80}'])
(r/'android-user').mkdir(exist_ok=True)
threading.Thread(target=maven_proxy.server.serve_forever,daemon=True).start()
t=time.monotonic();code=subprocess.call([str(r/'gradle-8.11.1/bin/gradle'),*args,*sys.argv[1:]],cwd=project,env=e)
print('Build exit:',code,'elapsed seconds:',round(time.monotonic()-t,1),flush=True);sys.exit(code)
