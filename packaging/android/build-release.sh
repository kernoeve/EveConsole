#!/usr/bin/env bash
# The phone app as it is given to people: signed, and looked at before anybody gets it.
#
#   ANDROID_SIGNING_PASSWORD=... packaging/android/build-release.sh VERSION KEYSTORE FINGERPRINT OUT
#
# FINGERPRINT is the file with the certificate the signature must come from, packaging/android/certificate-sha256.txt.
# OUT gets EveConsole-android.apk, which a phone installs, and EveConsole-android.aab, which Google Play takes.
#
# ⚠️ A phone takes an update only when it has the same signature. A release signed with another key could not be
# installed over the one before it by anybody, so a wrong certificate stops here.
set -euo pipefail

# KEYSTORE and OUT in full: the build runs in a folder of its own.
version=$1 keystore=$2 fingerprint=$3 out=$4
[[ $version =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "::error::A version is three numbers, as 1.2.3, and not $version"; exit 1; }
# Each part has three digits in the number Android compares: 1.2.1000 would be the same as 1.3.0.
IFS=. read -r major minor patch <<< "$version"
(( 10#$minor < 1000 && 10#$patch < 1000 )) || { echo "::error::Android has no number for $version: the second and third part stay below 1000"; exit 1; }
sdk=${ANDROID_HOME:?the Android SDK}
java=${JAVA_HOME:?a JDK}
: "${ANDROID_SIGNING_PASSWORD:?the password of the key}"
[ -s "$keystore" ] || { echo "::error::There is no signing key at $keystore"; exit 1; }
[ -s "$fingerprint" ] || { echo "::error::$fingerprint is missing: packaging/android/new-key.ps1 writes it"; exit 1; }
wanted=$(tr -d ':[:space:]' < "$fingerprint" | tr 'A-F' 'a-f')
root=$(cd "$(dirname "$0")/../.." && pwd)
mkdir -p "$out"
made=$root/src/EveConsole.Android/bin/Release/net10.0-android
rm -f "$made"/com.eveconsole.mobile*.a?[bk]

# ⚠️ From this folder: its global.json names the .NET and Android tools, and packages.lock.json goes with exactly those.
cd "$root/packaging/android"
# ⚠️ Passwords through the environment, never on the command line, which other programs can read and logs keep.
build() {
  dotnet build "$root/src/EveConsole.Android/EveConsole.Android.csproj" -c Release -v quiet -nologo \
    -p:Version="$version" -p:RestoreLockedMode=true \
    -p:AndroidSdkDirectory="$sdk" -p:JavaSdkDirectory="$java" \
    -p:AndroidPackageFormats=aab%3Bapk \
    -p:AndroidKeyStore=true -p:AndroidSigningKeyStore="$keystore" -p:AndroidSigningKeyAlias=eveconsole \
    -p:AndroidSigningStorePass=env:ANDROID_SIGNING_PASSWORD -p:AndroidSigningKeyPass=env:ANDROID_SIGNING_PASSWORD
}
# The code scanner comes from Maven Central, which now and then turns GitHub's machines away for asking too often (429).
log=$(mktemp)
for try in 1 2 3 4 5; do
  if build 2>&1 | tee "$log"; then break; fi
  if [ "$try" = 5 ] || ! grep -q "error XA4236" "$log"; then rm "$log"; exit 1; fi
  echo "Maven Central did not give the code scanner. Again in $((try * 45)) seconds."
  sleep $((try * 45))
done
rm "$log"

mv "$made/com.eveconsole.mobile-Signed.apk" "$out/EveConsole-android.apk"
mv "$made/com.eveconsole.mobile-Signed.aab" "$out/EveConsole-android.aab"

# ── What came out ──
tools=$(ls -d "$sdk"/build-tools/*/ | sort -V | tail -1)
signer=$(ls "$tools"lib/apksigner.jar)
"$java/bin/java" -jar "$signer" verify --print-certs "$out/EveConsole-android.apk" > "$out/signed.txt" || { cat "$out/signed.txt"; echo "::error::The app is not signed"; exit 1; }
got=$(sed -n 's/.*certificate SHA-256 digest: *//p' "$out/signed.txt" | head -1 | tr -d '[:space:]')
[ "$got" = "$wanted" ] || { echo "::error::Signed by $got, and not by $wanted: no phone could install it over the app it has"; exit 1; }
# The .aab carries its signature as a .jar does.
bundle=$("$java/bin/keytool" -printcert -jarfile "$out/EveConsole-android.aab" | tr -d ': ' | tr '[:upper:]' '[:lower:]')
grep -q "sha256$wanted" <<< "$bundle" || { echo "::error::The .aab is not signed by $wanted"; exit 1; }

badging=$("$tools"aapt2 dump badging "$out/EveConsole-android.apk")
code=$(sed -n "s/^package:.*versionCode='\([0-9]*\)'.*/\1/p" <<< "$badging")
grep -q "^package: name='com.eveconsole.mobile' .*versionName='$version'" <<< "$badging" || { echo "::error::Not version $version"; head -1 <<< "$badging"; exit 1; }
if grep -q "^application-debuggable" <<< "$badging"; then echo "::error::A debug build"; exit 1; fi
[ "$code" = $((major * 1000000 + minor * 1000 + patch)) ] || { echo "::error::Version $version has the number $code"; exit 1; }
rm "$out/signed.txt"
echo "EveConsole-android $version ($code), signed by $got"
ls -l "$out"
