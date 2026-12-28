<#
.SYNOPSIS
  Makes the key that signs the phone app, once, and hands it to the release build.

.DESCRIPTION
  Every phone remembers which key signed the app it has, and takes updates only from that one. So there is one key, for as
  long as the app exists, and whoever has it can make updates that phones accept.

  This asks for a password, makes the key outside the repository, writes its fingerprint (which is public) to
  packaging/android/certificate-sha256.txt, and stores key and password as secrets of the repository's "release"
  environment, which only a release from main can read. The password goes nowhere else and is not shown.

  KEEP A COPY of the key file and the password somewhere safe. Without them no installed app can be updated again.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File packaging\android\new-key.ps1
#>
param(
    # Where the key is kept. Never in the repository.
    [string]$Folder = (Join-Path $env:USERPROFILE 'EveConsole signing key'),
    [string]$Jdk = $(if (Test-Path 'C:\Android\jdk-21') { 'C:\Android\jdk-21' } else { $env:JAVA_HOME }),
    [string]$Repo = 'kernoeve/EveConsole',
    [string]$Fingerprint = (Join-Path $PSScriptRoot 'certificate-sha256.txt'),
    # The key only, nothing sent to GitHub.
    [switch]$NoUpload,
    # GitHub gets the key there is already: when it did not take it the first time, or has lost it.
    [switch]$UploadOnly,
    [securestring]$Password
)
$ErrorActionPreference = 'Stop'

function ConvertTo-Text([securestring]$Secret) { (New-Object System.Net.NetworkCredential('', $Secret)).Password }

$keytool = Join-Path $Jdk 'bin\keytool.exe'
if (-not (Test-Path $keytool)) { throw "No JDK at '$Jdk'. Name one with -Jdk." }
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$full = [IO.Path]::GetFullPath($Folder)
if ($full.StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) { throw 'The key must not be in the repository.' }
$file = Join-Path $full 'eveconsole-android.p12'
if ($UploadOnly) {
    if ($NoUpload) { throw 'Either -UploadOnly or -NoUpload.' }
    if (-not (Test-Path $file)) { throw "There is no key at $file." }
}
elseif (Test-Path $file) { throw "There is a key already: $file. A second one could not update any phone that has the app. To send this one to GitHub again: -UploadOnly" }
if (-not $NoUpload) {
    & gh auth status --hostname github.com | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Sign in to GitHub first: gh auth login' }
}

if (-not $Password) {
    if ($UploadOnly) { Write-Host 'The password the key was made with.' }
    else { Write-Host 'A password for the key: at least 12 characters, plain letters, digits and signs. Keep it in your password manager.' }
    $Password = Read-Host 'Password' -AsSecureString
    if (-not $UploadOnly -and (ConvertTo-Text $Password) -cne (ConvertTo-Text (Read-Host 'The same again' -AsSecureString))) { throw 'They are not the same. Nothing was made.' }
}
# Plain characters only: others reach the build machine as something else.
if ((ConvertTo-Text $Password) -notmatch '^[\x21-\x7e]{12,}$') { throw 'At least 12 characters, no spaces or accents. Nothing was made.' }

New-Item -ItemType Directory -Force -Path $full | Out-Null
$env:EVECONSOLE_KEY_PASSWORD = ConvertTo-Text $Password
try {
    # 100 years: Google Play wants one that lasts past 2033, and nothing renews it.
    if (-not $UploadOnly) { & $keytool -genkeypair -alias eveconsole -keyalg RSA -keysize 4096 -sigalg SHA256withRSA -validity 36500 -storetype PKCS12 `
        -keystore $file -storepass:env EVECONSOLE_KEY_PASSWORD -dname 'CN=EVE Console' }
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $file)) { throw 'The key could not be made.' }

    $listed = & $keytool -list -v -alias eveconsole -keystore $file -storepass:env EVECONSOLE_KEY_PASSWORD
    if ($LASTEXITCODE -ne 0) { throw 'The key does not open with that password. Nothing was sent.' }
    $sha = ($listed | Select-String -Pattern '([0-9A-F]{2}:){31}[0-9A-F]{2}' | Select-Object -First 1).Matches[0].Value
    if (-not $UploadOnly) { [IO.File]::WriteAllText($Fingerprint, "$sha`n") }
    elseif ((Get-Content $Fingerprint -Raw).Trim() -ne $sha) { throw "That is not the key the releases are signed with ($Fingerprint). Nothing was sent." }

    if (-not $NoUpload) {
        # Through the input, never as an argument, which other programs on this PC could read.
        [Convert]::ToBase64String([IO.File]::ReadAllBytes($file)) | & gh secret set ANDROID_SIGNING_KEY --env release --repo $Repo
        if ($LASTEXITCODE -ne 0) { throw "The key is made ($file), but GitHub did not take it. Try again with -UploadOnly." }
        $env:EVECONSOLE_KEY_PASSWORD | & gh secret set ANDROID_SIGNING_PASSWORD --env release --repo $Repo
        if ($LASTEXITCODE -ne 0) { throw "The key is made ($file), but GitHub did not take its password. Try again with -UploadOnly." }
    }
}
finally { Remove-Item Env:EVECONSOLE_KEY_PASSWORD -ErrorAction SilentlyContinue }

Write-Host ''
Write-Host "The key:         $file"
Write-Host "Its fingerprint: $sha"
Write-Host ''
Write-Host 'NOW KEEP A COPY of that file and its password somewhere that is not this PC.' -ForegroundColor Yellow
Write-Host 'If both are lost, nobody who has the app can ever update it.' -ForegroundColor Yellow
