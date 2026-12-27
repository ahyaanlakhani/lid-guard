$ErrorActionPreference = 'Stop'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
New-Item -ItemType Directory -Force "$PSScriptRoot\..\bin" | Out-Null
& $csc /nologo /target:exe "/out:$PSScriptRoot\..\bin\RecoveryTests.exe" "$PSScriptRoot\..\PowerRecovery.cs" "$PSScriptRoot\RecoveryTests.cs"
if ($LASTEXITCODE) { throw 'Test compilation failed' }
& "$PSScriptRoot\..\bin\RecoveryTests.exe"
if ($LASTEXITCODE) { throw 'Recovery tests failed' }

& $csc /nologo /target:exe "/out:$PSScriptRoot\..\bin\WorkPolicyTests.exe" "$PSScriptRoot\..\WorkPolicy.cs" "$PSScriptRoot\WorkPolicyTests.cs"
if ($LASTEXITCODE) { throw 'Work policy test compilation failed' }
& "$PSScriptRoot\..\bin\WorkPolicyTests.exe"
if ($LASTEXITCODE) { throw 'Work policy tests failed' }

. "$PSScriptRoot\..\sources.ps1"
& $csc /nologo /target:exe /main:SecureSessionTests "/out:$PSScriptRoot\..\bin\SecureSessionTests.exe" $LidGuardRefs $LidGuardSources "$PSScriptRoot\SecureSessionTests.cs"
if ($LASTEXITCODE) { throw 'Session test compilation failed' }
& "$PSScriptRoot\..\bin\SecureSessionTests.exe"
if ($LASTEXITCODE) { throw 'Secure session tests failed' }


& $csc /nologo /target:exe /main:FeatureTests "/out:$PSScriptRoot\..\bin\FeatureTests.exe" $LidGuardRefs $LidGuardSources "$PSScriptRoot\FeatureTests.cs"
if ($LASTEXITCODE) { throw 'Feature test compilation failed' }
& "$PSScriptRoot\..\bin\FeatureTests.exe"
if ($LASTEXITCODE) { throw 'Feature tests failed' }
