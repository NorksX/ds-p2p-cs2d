# Exports every diagrams/*.drawio to a 2x PNG next to it (needs draw.io desktop).
param([string]$Only = "*")
$drawio = "$env:LOCALAPPDATA\Programs\draw.io\draw.io.exe"
$dir = Join-Path $PSScriptRoot "..\diagrams"
Get-ChildItem $dir -Filter "$Only.drawio" | ForEach-Object {
    $png = [IO.Path]::ChangeExtension($_.FullName, ".png")
    & $drawio -x -f png -s 2 --border 0 -o $png $_.FullName | Out-Null
    Write-Output "$($_.Name) -> $(Split-Path $png -Leaf)"
}
