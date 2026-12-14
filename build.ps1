param([switch]$Tests,[switch]$RendererOnly,[switch]$Icon,[Version]$CoreVersion)
$ErrorActionPreference="Stop"
Set-Location -LiteralPath $PSScriptRoot
$fx="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$cc=Join-Path (Split-Path (Get-Command dotnet).Source) "sdk\$(dotnet --version)\Roslyn\bincore\csc.dll"
$flags=@('/nologo','/noconfig','/nostdlib+','/langversion:latest','/optimize+','/platform:x64',"/r:$fx\mscorlib.dll","/r:$fx\System.dll","/r:$fx\System.Core.dll","/r:$fx\System.Drawing.dll","/r:$fx\System.Windows.Forms.dll")
if($Tests -or $RendererOnly){
 & dotnet $cc @flags /target:winexe /out:tests\Renderer.exe tests\Renderer.cs
 if($LASTEXITCODE -ne 0){throw 'Renderer build failed'}
}
if($RendererOnly){return}
$metadata=Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\UnionMetadata\*\Windows.winmd" -File | Where-Object { $_.Directory.Name -match '^\d+\.' } | Sort-Object {[version]$_.Directory.Name} -Descending | Select-Object -First 1
if(!$metadata){throw 'Windows 10 or 11 SDK metadata is required for the compositor.'}
$flags+=@("/r:$($metadata.FullName)","/r:$fx\System.Runtime.dll","/r:$fx\System.Runtime.InteropServices.WindowsRuntime.dll","/r:$fx\System.Runtime.WindowsRuntime.dll","/r:$fx\System.Numerics.dll","/r:$fx\System.Numerics.Vectors.dll",'Backdrop.cs')
if($Icon) {
 & dotnet $cc @flags /target:exe /out:tests\MakeIcon.exe tests\Icon.cs Glass.cs
 if($LASTEXITCODE -ne 0){throw 'Icon build failed'}
 & .\tests\MakeIcon.exe
 if($LASTEXITCODE -ne 0){throw 'Icon generation failed'}
}
if((Get-FileHash vendor\PresentMon.exe).Hash -ne '809c339627136cb618b1c702a330045614d90bed42a9a4c74f0d817d8142845a'){throw 'Unexpected PresentMon binary'}
$flags+=@('Engine.cs','Main.cs','Background.cs','Plot.cs','Overlay.cs','Usage.cs','Telemetry.cs','Glass.cs','Analysis.cs','Import.cs','DetailPlot.cs','Archive.cs',"/r:$fx\System.IO.Compression.dll")
$flags+=@('AutoPair.cs',"/r:$fx\System.Runtime.Serialization.dll","/r:$fx\System.Xml.dll")
$flags+=@('Update.cs','UpdateUI.cs','/resource:Publisher.xml,Publisher.xml',"/r:$fx\System.Net.Http.dll")
$flags+=@('ShaderLog.cs','ShaderReport.cs','ShaderUI.cs','Gameplay.cs')
if($CoreVersion){
 if($CoreVersion.Build -lt 0){throw 'Specify a three-part version.'}
 $ver=$CoreVersion.ToString(3)+'.0'
 $dir=New-Item -ItemType Directory -Path "release\$ver" -Force
 $versionFile=Join-Path $dir.FullName 'Version.cs'
 Set-Content -LiteralPath $versionFile -Encoding UTF8 -Value ('[assembly:System.Reflection.AssemblyVersion("'+$ver+'")]')
 & dotnet $cc @flags /target:library /define:UPDATE_CORE "/out:$dir\clearlyFPS.Core.dll" $versionFile
 if($LASTEXITCODE -ne 0){throw 'Update build failed'}
 return
}
& dotnet $cc @flags /resource:vendor\PresentMon.exe,PresentMon.exe /resource:vendor\LICENSE.txt,LICENSE.txt /target:winexe /out:clearlyFPS.exe /win32icon:clearlyFPS.ico
if($LASTEXITCODE -ne 0){throw 'App build failed'}
if($Tests){
 & dotnet $cc @($flags[0..10]) "/r:$fx\System.IO.Compression.dll" /target:exe /out:clearlyFPSCheck.exe /r:clearlyFPS.exe tests\Check.cs
 if($LASTEXITCODE -ne 0){throw 'Check build failed'}
}
