param([Parameter(Mandatory=$true)][string]$Game, [string]$Loader=$Game)
$Game=(Resolve-Path -LiteralPath $Game).Path
$Loader=(Resolve-Path -LiteralPath $Loader).Path
$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try {
    $managed=Join-Path $Game 'Frosthaven_Data\Managed'
    $sdk=Join-Path (Split-Path (Get-Command dotnet).Source) "sdk\$(dotnet --version)\Roslyn\bincore\csc.dll"
    $refs=foreach($file in 'mscorlib','netstandard','System','System.Core','System.Drawing','UnityEngine','UnityEngine.CoreModule','UnityEngine.TextRenderingModule','UnityEngine.IMGUIModule','UnityEngine.InputLegacyModule','UnityEngine.UIModule','UnityEngine.UI','UnityEngine.ImageConversionModule','Unity.TextMeshPro','Unity.InputSystem','ScenarioRuleLibrary','ForsthavenRuleLibrary','Assembly-CSharp'){
        "/r:$managed\$file.dll"
    }
    $dest='out\BepInEx\plugins\FHViewer'
    New-Item -Force -ItemType Directory $dest | Out-Null
    dotnet $sdk /nologo /nostdlib /target:library /optimize+ /langversion:latest $refs "/r:$Loader\BepInEx\core\BepInEx.dll" "/out:$dest\FHViewer.dll" /resource:..\art.idx,art.idx ..\Art.cs @(Get-ChildItem *.cs -Name)
    if($LASTEXITCODE){throw "Build failed"}
} finally {Pop-Location}
