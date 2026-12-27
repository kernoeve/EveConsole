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

A line typed at it is an alarm going off, for the phone's notifications; one that ends in a question mark can be answered. A phone
that connects with the address, `10.0.2.2:21599`, is let in after a few seconds.

The screens themselves need no phone at all: `tools/CompanionCheck` draws and taps them against that server on every pull
request.

## Before it is given to anyone

- a signing key, kept outside the repository
- a look at what is in it: the app shows `src/EveConsole.Mobile/Assets/notices.txt`, which is kept by hand. A package added to it
  or to `src/EveConsole.Android` is added there. `tools/NoticesCheck` covers the PC's releases only.
