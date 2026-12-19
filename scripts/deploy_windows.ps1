#!/usr/bin/env pwsh
param(
    [ValidateSet('Publish', 'Package', 'All')]$Stage = 'All'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

Set-Location (Join-Path $PSScriptRoot '..')

if ($Stage -ne 'Package') {
    dotnet publish BassNotes.csproj -c Release -r win-x64 -p:DebugType=None -p:DebugSymbols=false
    if ($LASTEXITCODE -ne 0) { throw 'Windows publish failed.' }
    if ($Stage -eq 'Publish') { return }
}

$version = dotnet msbuild BassNotes.csproj -nologo -getProperty:Version
if ($LASTEXITCODE -ne 0) { throw 'Could not read the app version.' }

New-Item -ItemType Directory -Force -Path dist | Out-Null
$archive = "dist/BassNotes-$version-Windows-x64.zip"
Compress-Archive -Path 'bin/Release/net10.0/win-x64/publish/*' -DestinationPath $archive -Force
Write-Host "Created $archive"
