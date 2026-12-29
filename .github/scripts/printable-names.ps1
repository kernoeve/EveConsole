# Gives names in a built assembly that hold control characters printable ones, for the coverage report.
#
# Avalonia's XAML compiler puts such characters in the names of the types it makes for each view. They are allowed
# in an assembly but not in XML, which is what the coverage report is: "dotnet-coverage merge" stops at them
# ("hexadecimal value 0x01, is an invalid character") and leaves no report. Leaving those types out of the recording
# does not help, as the report also lists by name what was left out.
#
# Each such character becomes a letter, so every name keeps its length and nothing else in the file moves. Code finds
# types by number, not by name, so the app runs as before. Only for measuring: what is released is never changed.
param([Parameter(Mandatory)][string]$Path)
$ErrorActionPreference = 'Stop'

$file   = (Resolve-Path $Path).Path
$latin1 = [Text.Encoding]::GetEncoding(28591)   # one character for each byte, both ways
$text   = $latin1.GetString([IO.File]::ReadAllBytes($file))
$bytes  = $latin1.GetBytes($text)

# The metadata starts with its signature, a version text, and then where each part of it is (ECMA-335, II.24.2).
$root = $text.IndexOf("BSJB$([char]1)$([char]0)$([char]1)$([char]0)", [StringComparison]::Ordinal)
if ($root -lt 0) { throw "$file has no .NET metadata" }
$at    = $root + 16 + [BitConverter]::ToInt32($bytes, $root + 12)
$count = [BitConverter]::ToUInt16($bytes, $at + 2)
$at   += 4
$start = -1
for ($i = 0; $i -lt $count; $i++) {
  $end  = $text.IndexOf([char]0, $at + 8)
  $name = $text.Substring($at + 8, $end - $at - 8)
  if ($name -eq '#Strings') { $start = $root + [BitConverter]::ToInt32($bytes, $at); $size = [BitConverter]::ToInt32($bytes, $at + 4) }
  $at += 8 + 4 * [math]::Floor($name.Length / 4 + 1)
}
if ($start -lt 0) { throw "$file has no names" }

$names   = $text.Substring($start, $size)
$found   = [regex]::Matches($names, '[\x01-\x1F]')
foreach ($m in $found) { $bytes[$start + $m.Index] = [byte](0x40 + [int]$m.Value[0]) }
[IO.File]::WriteAllBytes($file, $bytes)
Write-Output "$($found.Count) control characters in the names of $file replaced"
