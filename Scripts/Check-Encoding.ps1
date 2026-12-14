#Requires -Version 7
<#
.SYNOPSIS
    Prüft, dass alle Textdateien im Repo gültiges UTF-8 ohne BOM sind.

.DESCRIPTION
    Prüft von Git verfolgte und neue, nicht ignorierte Textdateien (worktrees/, out/, bin/, obj/ und .git/
    sind ausgeschlossen). Bricht mit Exit-Code 1 ab, wenn eine Datei ein BOM hat oder kein gültiges UTF-8 ist.
    Ob eine Datei Text ist, entscheidet Git.

.PARAMETER Fix
    Entfernt BOMs direkt in den Dateien. Ungültiges UTF-8 lässt sich nicht automatisch reparieren.

.EXAMPLE
    .\Scripts\Check-Encoding.ps1

.EXAMPLE
    .\Scripts\Check-Encoding.ps1 -Fix
#>
[CmdletBinding()]
param(
    [switch]$Fix
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)

Set-Location (Split-Path $PSScriptRoot -Parent)

$excluded = '^(worktrees|out|bin|obj|\.git)/|/(bin|obj)/'
$strictUtf8 = [Text.UTF8Encoding]::new($false, $true)
$checked = 0
$withBom = @()
$invalid = @()

# ls-files --eol: "<index> <worktree> <attr><TAB><path>"; -z separates entries with NUL
$entries = @((git -c core.quotepath=off ls-files --eol -z) -split "`0" | Where-Object { $_ })
if ($LASTEXITCODE -ne 0) { throw 'git ls-files fehlgeschlagen.' }
$entries += @((git -c core.quotepath=off ls-files --others --exclude-standard --eol -z) -split "`0" | Where-Object { $_ })
if ($LASTEXITCODE -ne 0) { throw 'git ls-files --others fehlgeschlagen.' }

foreach ($entry in $entries) {
    $info, $path = $entry -split "`t", 2
    if ($path -match $excluded) { continue }
    if ($info -match '^i/-text|^i/\s+w/-text' -or -not (Test-Path -LiteralPath $path -PathType Leaf)) { continue }

    $full = Join-Path $PWD $path
    $bytes = [IO.File]::ReadAllBytes($full)
    $checked++
    if ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) {
        $withBom += $path
        if ($Fix) {
            $withoutBom = [byte[]]::new($bytes.Length - 3)
            [Array]::Copy($bytes, 3, $withoutBom, 0, $withoutBom.Length)
            [IO.File]::WriteAllBytes($full, $withoutBom)
            $bytes = $withoutBom
        }
    }
    try { $null = $strictUtf8.GetString($bytes) }
    catch [Text.DecoderFallbackException] { $invalid += $path }
}

foreach ($path in $invalid) { Write-Host "Kein gültiges UTF-8: $path" }
foreach ($path in $withBom) { Write-Host "$(if ($Fix) { 'BOM entfernt' } else { 'BOM' }): $path" }
Write-Host "$checked Textdateien geprüft, $($withBom.Count) mit BOM, $($invalid.Count) kein gültiges UTF-8."

if ($invalid.Count -gt 0 -or ($withBom.Count -gt 0 -and -not $Fix)) {
    if ($withBom.Count -gt 0 -and -not $Fix) { Write-Host 'BOMs entfernen: .\Scripts\Check-Encoding.ps1 -Fix' }
    exit 1
}
