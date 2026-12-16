#Requires -Version 7
<#
.SYNOPSIS
    Erstellt ein Release in zwei Schritten. Das Skript merged nie selbst eine PR.

.DESCRIPTION
    Schritt 1 (ohne -Finish), auf aktuellem, sauberem develop:
      Legt den Branch release/<Version> von develop an, setzt die Version in der .csproj, pusht den Branch
      und erstellt die PR nach main. Die PR wird geprüft und vom Nutzer gemergt.

    Schritt 2 (-Finish), nach dem Merge der Release-PR:
      Setzt den Tag v<Version> auf origin/main, baut das Artefakt, erstellt das GitHub-Release und eine PR
      sync/<Version> -> develop, damit die Version auch auf develop stimmt. Der Branch sync/<Version> zeigt auf
      origin/main; er existiert, weil GitHub den Quell-Branch einer PR nach dem Merge löscht und main sonst
      verschwinden würde. Auch diese PR mergt der Nutzer (nicht per Squash).

    Der Changelog-Eintrag für die Version (CHANGELOG.md, Überschrift "## <Version> (<Datum>)") muss vor
    Schritt 1 auf develop stehen. Den Ablauf beschreibt der Skill "release" und .claude/release.md.

.PARAMETER Version
    Die Release-Version im Format Major.Minor.Patch (z.B. 1.2.3).

.PARAMETER Finish
    Führt Schritt 2 aus (nach dem Merge der Release-PR).

.EXAMPLE
    .\Scripts\Release.ps1 -Version 1.2.3

.EXAMPLE
    .\Scripts\Release.ps1 -Version 1.2.3 -Finish
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)]
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version,

    [switch]$Finish
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$solutionRoot  = Split-Path -Parent $PSScriptRoot
$csprojRelPath = 'InvoiceSearch/InvoiceSearch.csproj'
$csprojPath    = Join-Path $solutionRoot 'InvoiceSearch' 'InvoiceSearch.csproj'
$changelogPath = Join-Path $solutionRoot 'CHANGELOG.md'
$branch        = "release/$Version"
$tag           = "v$Version"

function Assert-ExitCode {
    param([string]$Message)
    if ($LASTEXITCODE -ne 0) { throw "$Message (Exit-Code $LASTEXITCODE)" }
}

function Assert-ChangelogEntry {
    if (-not (Test-Path $changelogPath)) { throw "CHANGELOG.md nicht gefunden: $changelogPath" }
    if (-not (Select-String -Path $changelogPath -Pattern "^## $([regex]::Escape($Version))\b" -Quiet)) {
        throw "CHANGELOG.md hat keinen Eintrag '## $Version'. Zuerst den freigegebenen Changelog nach develop bringen."
    }
}

function Get-ChangelogSection {
    $lines = Get-Content $changelogPath -Encoding utf8
    $start = ($lines | Select-String -Pattern "^## $([regex]::Escape($Version))\b" | Select-Object -First 1).LineNumber
    $section = @()
    for ($i = $start; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match '^## ') { break }
        $section += $lines[$i]
    }
    ($section -join "`n").Trim()
}

if (-not (Get-Command gh -ErrorAction SilentlyContinue)) {
    throw 'GitHub CLI (gh) ist nicht installiert. Bitte installieren: https://cli.github.com/'
}
if (-not (Test-Path $csprojPath)) {
    throw "Projektdatei nicht gefunden: $csprojPath"
}

Push-Location $solutionRoot
try {
    $dirty = git status --porcelain
    Assert-ExitCode 'git status fehlgeschlagen.'
    if ($dirty) { throw 'Das Arbeitsverzeichnis hat uncommittete Änderungen. Bitte zuerst committen oder verwerfen.' }

    Assert-ChangelogEntry

    if (-not $Finish) {
        git ls-remote --exit-code --heads origin main | Out-Null
        Assert-ExitCode 'Der Branch main existiert nicht auf origin. Bitte zuerst main wiederherstellen (z.B. von develop oder dem letzten Release-Tag), bevor ein Release erstellt wird.'

        # --- Schritt 1: Release-Branch und PR nach main ---
        $currentBranch = git rev-parse --abbrev-ref HEAD
        Assert-ExitCode 'git rev-parse fehlgeschlagen.'
        if ($currentBranch -ne 'develop') {
            throw "Bitte zuerst auf den Branch 'develop' wechseln. Aktueller Branch: $currentBranch"
        }

        Write-Host 'Aktualisiere develop...' -ForegroundColor Cyan
        git pull --ff-only origin develop
        Assert-ExitCode 'git pull fehlgeschlagen.'

        git fetch origin --tags
        Assert-ExitCode 'git fetch fehlgeschlagen.'
        if (git tag --list $tag) { throw "Tag '$tag' existiert bereits." }

        Write-Host "Erstelle Release-Branch '$branch' ..." -ForegroundColor Cyan
        git checkout -b $branch
        Assert-ExitCode "Branch '$branch' konnte nicht erstellt werden."

        Write-Host "Setze Version $Version in $csprojPath ..." -ForegroundColor Cyan
        [xml]$csproj = Get-Content $csprojPath -Raw
        $propertyGroup = $csproj.Project.PropertyGroup | Select-Object -First 1
        foreach ($name in 'Version', 'AssemblyVersion', 'FileVersion') {
            $node = $propertyGroup.SelectSingleNode($name)
            if ($null -eq $node) {
                $node = $csproj.CreateElement($name)
                $propertyGroup.AppendChild($node) | Out-Null
            }
            $node.InnerText = $Version
        }
        $writer = [System.IO.StreamWriter]::new($csprojPath, $false, [System.Text.UTF8Encoding]::new($false))
        try { $csproj.Save($writer) } finally { $writer.Dispose() }

        git add $csprojRelPath
        Assert-ExitCode 'git add fehlgeschlagen.'
        git commit -m "Version $Version"
        Assert-ExitCode 'Commit fehlgeschlagen.'

        git push -u origin $branch
        Assert-ExitCode 'Push fehlgeschlagen.'

        Write-Host "Erstelle Pull Request von '$branch' nach 'main' ..." -ForegroundColor Cyan
        $body = "Release **$Version**.`n`n$(Get-ChangelogSection)`n`nNach dem Merge: ``.\Scripts\Release.ps1 -Version $Version -Finish``"
        $prUrl = gh pr create --base main --head $branch --title "Release $Version" --body $body
        Assert-ExitCode 'PR-Erstellung fehlgeschlagen.'
        Write-Host "Pull Request erstellt: $prUrl" -ForegroundColor Green
        Write-Host "Die PR wird nicht gemergt. Nach dem Merge: .\Scripts\Release.ps1 -Version $Version -Finish" -ForegroundColor Yellow

        git checkout develop
        Assert-ExitCode 'Rückwechsel auf develop fehlgeschlagen.'
        return
    }

    # --- Schritt 2 (-Finish): Tag, Artefakt, GitHub-Release, Version zurück nach develop ---
    git fetch origin main develop --tags
    Assert-ExitCode 'git fetch fehlgeschlagen.'

    $mainVersion = (git show "origin/main:$csprojRelPath" | Select-String -Pattern '<Version>(.+?)</Version>').Matches[0].Groups[1].Value
    Assert-ExitCode 'Version auf origin/main nicht lesbar.'
    if ($mainVersion -ne $Version) {
        throw "Auf origin/main steht Version $mainVersion statt $Version. Wurde die Release-PR schon gemergt?"
    }
    if (git tag --list $tag) { throw "Tag '$tag' existiert bereits lokal." }
    if (git ls-remote --tags origin $tag) { throw "Tag '$tag' existiert bereits auf origin." }

    Write-Host "Setze Tag '$tag' auf origin/main ..." -ForegroundColor Cyan
    git tag -a $tag origin/main -m "Release $Version"
    Assert-ExitCode "Tag '$tag' konnte nicht erstellt werden."
    git push origin $tag
    Assert-ExitCode "Tag '$tag' konnte nicht gepusht werden."

    # Build aus einem eigenen Worktree am Tag, damit weder develop noch lokale Änderungen ins Artefakt gelangen
    $artifactName = "InvoiceSearch_$Version"
    $artifactsDir = Join-Path $solutionRoot 'artifacts'
    $buildTree    = Join-Path $artifactsDir "build-$Version"
    $publishDir   = Join-Path $artifactsDir 'publish' $artifactName
    $zipPath      = Join-Path $artifactsDir "$artifactName.zip"

    Write-Host 'Erstelle Release-Build ...' -ForegroundColor Cyan
    git worktree add --detach $buildTree $tag
    Assert-ExitCode 'Build-Worktree konnte nicht angelegt werden.'
    try {
        # Die Konsolen-EXE verweist auf die App, ihr Publish enthält deshalb beide Programme
        dotnet publish (Join-Path $buildTree 'InvoiceSearch.Cli' 'InvoiceSearch.Cli.csproj') -c Release -o $publishDir --self-contained false
        Assert-ExitCode 'dotnet publish fehlgeschlagen.'
        foreach ($exe in 'InvoiceSearch.exe', 'InvoiceSearch.Cli.exe') {
            if (-not (Test-Path (Join-Path $publishDir $exe))) { throw "$exe fehlt im Release-Build." }
        }
    }
    finally {
        git worktree remove --force $buildTree
    }

    Write-Host "Erstelle ZIP-Archiv '$artifactName.zip' ..." -ForegroundColor Cyan
    if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
    Compress-Archive -Path "$publishDir\*" -DestinationPath $zipPath -CompressionLevel Optimal
    Write-Host "Archiv erstellt: $zipPath" -ForegroundColor Green

    Write-Host "Erstelle GitHub Release '$tag' mit Artefakt ..." -ForegroundColor Cyan
    $notesFile = Join-Path $artifactsDir "notes-$Version.md"
    [System.IO.File]::WriteAllText($notesFile, (Get-ChangelogSection), [System.Text.UTF8Encoding]::new($false))
    gh release create $tag $zipPath --title "Release $Version" --notes-file $notesFile --verify-tag --latest
    Assert-ExitCode 'GitHub Release konnte nicht erstellt werden.'
    Write-Host "GitHub Release '$tag' erfolgreich erstellt." -ForegroundColor Green

    # GitHub löscht den Quell-Branch einer PR beim Merge. Eine PR direkt von main würde main löschen,
    # deshalb kommt die Rück-PR von einem eigenen Branch, der auf origin/main zeigt.
    $syncBranch = "sync/${Version}"
    Write-Host "Lege Branch '$syncBranch' auf origin/main an ..." -ForegroundColor Cyan
    git push origin "refs/remotes/origin/main:refs/heads/$syncBranch"
    Assert-ExitCode "Branch '$syncBranch' konnte nicht gepusht werden."

    Write-Host "Erstelle Pull Request '$syncBranch' -> develop, damit die Version auf develop stimmt ..." -ForegroundColor Cyan
    $syncBody = "Zieht die Release-Version **$Version** und den Merge-Commit von main nach develop. Der Branch '$syncBranch' zeigt auf main, damit GitHub beim Merge nicht main löscht. Nicht per Squash mergen."
    $syncUrl = gh pr create --base develop --head $syncBranch --title "Release $Version zurück nach develop" --body $syncBody
    Assert-ExitCode "PR '$syncBranch' -> develop konnte nicht erstellt werden."
    Write-Host "Pull Request erstellt: $syncUrl" -ForegroundColor Green

    Write-Host "`nRelease $Version abgeschlossen. Die PR '$syncBranch' -> develop muss noch gemergt werden (ohne Squash)." -ForegroundColor Green
}
finally {
    Pop-Location
}
