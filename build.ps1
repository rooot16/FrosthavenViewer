$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    & $compiler /nologo /platform:x64 /optimize+ /target:exe /r:System.Drawing.dll /r:System.Web.Extensions.dll `
        '/resource:board.html,board.html' '/resource:art.idx,art.idx' '/resource:names.idx,names.idx' `
        /out:FHViewer.exe FrostBattle.cs Viewer.cs Art.cs
    if ($LASTEXITCODE -ne 0) { throw 'FHViewer build failed.' }
} finally {
    Pop-Location
}
