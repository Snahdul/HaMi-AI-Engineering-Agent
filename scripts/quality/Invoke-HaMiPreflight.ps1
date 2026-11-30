# Shared preflight for reviewed implementation candidates and GitHub CI.
# Never execute untrusted agent-generated projects on a privileged host.
[CmdletBinding()]
param(
    [ValidateSet('All', 'Restore', 'Dependencies', 'Build', 'Format')]
    [string]$Phase = 'All',
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{40}$')][string]$Candidate,
    [AllowEmptyString()][ValidatePattern('^$|^[0-9a-f]{40}$')][string]$Base = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$project = 'tests/HaMi.Agentic.JobState.Probe/HaMi.Agentic.JobState.Probe.csproj'

function Invoke-CheckedNative {
    param([string]$Command, [string[]]$Arguments)
    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$Command failed (exit $LASTEXITCODE)."
    }
}

function Assert-Candidate {
    $head = (Invoke-CheckedNative git @('--no-replace-objects', 'rev-parse', 'HEAD')).Trim()
    if ($head -cne $Candidate) { throw 'Preflight candidate SHA mismatch.' }
    $status = Invoke-CheckedNative git @('--no-replace-objects', 'status', '--porcelain=v1', '--untracked-files=all')
    if ($status) { throw 'Preflight requires an unchanged, clean candidate.' }
    if ($Base) {
        if ((Invoke-CheckedNative git @('--no-replace-objects', 'rev-parse', '--is-shallow-repository')).Trim() -ne 'false') {
            throw 'Preflight requires complete Git history.'
        }
        Invoke-CheckedNative git @('--no-replace-objects', 'merge-base', '--is-ancestor', $Base, $Candidate)
    }
}

$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$gitRoot = (Invoke-CheckedNative git @('--no-replace-objects', 'rev-parse', '--show-toplevel')).Trim()
if ((Resolve-Path $gitRoot).Path -cne $root -or (Get-Location).Path -cne $root) {
    throw 'Run preflight from the repository root.'
}
if ($Phase -in @('All', 'Format') -and -not $Base) {
    throw 'Full preflight and format verification require an exact reviewed base SHA.'
}

Assert-Candidate
Write-Host "PREFLIGHT_CANDIDATE=$Candidate"
Write-Host "PREFLIGHT_BASE=$Base"
$phases = if ($Phase -eq 'All') { @('Restore', 'Dependencies', 'Build', 'Format') } else { @($Phase) }
foreach ($current in $phases) {
    switch ($current) {
        'Restore' {
            Invoke-CheckedNative dotnet @('restore', $project, '-p:NuGetAudit=true', '-p:NuGetAuditMode=all', '-p:NuGetAuditLevel=low')
        }
        'Dependencies' {
            Invoke-CheckedNative dotnet @('package', 'list', '--project', $project, '--include-transitive', '--no-restore')
        }
        'Build' {
            Invoke-CheckedNative dotnet @('build', $project, '--configuration', 'Release', '--no-restore', '-p:EnableNETAnalyzers=true', '-p:RunAnalyzersDuringBuild=true', '-p:TreatWarningsAsErrors=true')
        }
        'Format' {
            & (Join-Path $PSScriptRoot 'Invoke-HaMiFormat.ps1') -Base $Base -Mode Check -SmokeIfEmpty
        }
    }
    Assert-Candidate
    Write-Host "PREFLIGHT_PHASE_PASS=$current $Candidate"
}
if ($Phase -eq 'All') { Write-Host "PREFLIGHT_PASS=$Candidate" }
