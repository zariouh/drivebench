#!/usr/bin/env bash
set -euo pipefail
peer=$(realpath "$1")
source=$(realpath "$2")
out=$(realpath "$3")
scratch=$(mktemp -d)
cat > "$scratch/pom.xml" <<'POM'
<project xmlns="http://maven.apache.org/POM/4.0.0">
  <modelVersion>4.0.0</modelVersion>
  <groupId>com.drivebench.investigation</groupId><artifactId>peer-compiler</artifactId><version>1</version>
  <dependencies><dependency><groupId>org.jetbrains.kotlin</groupId><artifactId>kotlin-compiler-embeddable</artifactId><version>2.1.20</version></dependency></dependencies>
</project>
POM
mvn -q -B -f "$scratch/pom.xml" dependency:build-classpath "-Dmdep.outputFile=$scratch/classpath"
test "$(grep -Fc 'columns * 65_536' "$source")" = 1
test "$(grep -Fc '320_000_000' "$source")" = 1
sed -e 's/columns \* 65_536/columns * 131_072/' -e 's/320_000_000/950_000_000/' "$source" > "$scratch/Peer.kt"
cp "$peer"/{peer-B.jar,kotlin-stdlib.jar,jna-5.17.0.jar} "$out/"
java -cp "$(cat "$scratch/classpath")" org.jetbrains.kotlin.cli.jvm.K2JVMCompiler -jvm-target 17 -no-stdlib -no-reflect   "-Xfriend-paths=$peer/peer-B.jar" -classpath "$peer/peer-B.jar:$peer/kotlin-stdlib.jar:$peer/jna-5.17.0.jar"   -d "$out/sustained.jar" "$scratch/Peer.kt"
