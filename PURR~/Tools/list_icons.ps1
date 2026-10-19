# lists PURR's components / volume components / assets and whether their script has an [Icon]
Get-ChildItem -Recurse (Join-Path $PSScriptRoot '..\..\Runtime\PURR') -Filter *.cs | ForEach-Object {
    $t = Get-Content $_.FullName -Raw
    $m = [regex]::Matches($t, '(VolumeComponentMenu|AddComponentMenu|CreateAssetMenu)\((fileName = )?"([^"]+)"')
    foreach ($x in $m) {
        $has = if ($t -match '\[Icon\(') { 'ICON' } else { '-' }
        '{0,-5} {1,-40} {2}' -f $has, $_.Name, $x.Groups[3].Value
    }
}
