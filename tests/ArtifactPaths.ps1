# Shared layout for isolated programs, synthetic user data and evaluation reports.
$artifactRoot = Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts'
$testRoot = Join-Path $artifactRoot 'tests'
$reportRoot = Join-Path $artifactRoot 'reports'
