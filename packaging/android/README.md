# The phone app for Android

`src/EveConsole.Android` is the Android program; its screens are in `src/EveConsole.Mobile`, and what it says to the PC in
`src/EveConsole.Companion`. It is not in `EveConsole.slnx`, because it needs tools most who build EVE Console do not have:

- .NET's Android workload: `dotnet workload install android`
- a JDK, 21
- the Android SDK, with `platforms;android-36` and `build-tools;36.0.0`

Build it from the repository root, naming the two folders:

```
dotnet build src/EveConsole.Android -c Release -p:AndroidSdkDirectory=C:\Android\sdk -p:JavaSdkDirectory=C:\Android\jdk-21
```

The file to install is `src/EveConsole.Android/bin/Release/net10.0-android/com.eveconsole.mobile-Signed.apk`, for phones and
for an emulated one alike. Without a key of its own a build is signed with the debug key of the PC
that made it, and a phone takes an update only when it was signed with the same key.

## Trying it without a phone

`dotnet run --project tools/CompanionCheck -c Release -- --serve` is the PC's side with a made-up database. It prints a link,
and draws the same as a code, that an emulated phone on this PC can use:

```
adb shell "am start -a android.intent.action.VIEW -d 'LINK' com.eveconsole.mobile"
```

A line typed at it is an alarm going off, for the phone's notifications; one that ends in a question mark can be answered,
and `seen` is somebody at the PC seeing to it. A phone that connects with the address, `10.0.2.2:21599`, is let in after a few seconds.

The screens themselves need no phone at all: `tools/CompanionCheck` draws and taps them against that server on every pull
request.

## The signing key

A phone takes an update only from the key that signed the app it has, so there is one, for as long as the app exists.
`new-key.ps1` makes it, once:

```
powershell -ExecutionPolicy Bypass -File packaging\android\new-key.ps1
```

It asks for a password, keeps the key in a folder outside the repository, stores both as secrets of the repository's `release`
environment, which only a release from `main` can read, and writes the key's fingerprint to `certificate-sha256.txt`. That
file is public and belongs in the repository: a release is compared with it.

⚠️ Keep a copy of the key and its password somewhere that is not that PC. GitHub does not give a secret back, and without them
nobody who has the app can update it.

`build-release.sh` builds and signs both files and looks at what came out: the signature, the version, that it is no debug
build. A release runs it with the key, and a pull request that changes the phone app with one it throws away.

- `EveConsole-android.apk` is on the release, for a phone to install.
- `EveConsole-android.aab` is what Google Play takes. It is kept with the release's run on GitHub, under Artifacts.

Both use exactly the .NET and Android tools that `global.json` here names, whatever else is installed. The .NET that is in the app
comes with them, so they are raised now and then, together with `src/EveConsole.Android/packages.lock.json`, which a plain restore
in this folder writes anew.

The number Android compares is made from the version: 1.2.3 is 1002003.

An app built on a PC has that PC's debug key. To go from one to a release, it is uninstalled first, and connected to the PC anew.

## Google Play

Google signs what its store gives out. ⚠️ Its own key is the default for a new app, and with that one the app from the store and
the one from GitHub could not update each other. So this key is given to it (Play Console, Play app signing, change key) before
the first release to open testing or production, after which it cannot be chosen any more.

## Before it is given to anyone

- a look at what is in it: the app shows `src/EveConsole.Mobile/Assets/notices.txt`, which is kept by hand. A package added to it
  or to `src/EveConsole.Android` is added there. `tools/NoticesCheck` covers the PC's releases only.
