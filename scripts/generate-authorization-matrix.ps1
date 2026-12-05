<#
.SYNOPSIS
    Regenera la matriz reproducible de autorización (endpoint × protección × permiso × ámbito)
    y la incrusta en el ADR 0039 entre los marcadores BEGIN/END AUTHORIZATION MATRIX.

.DESCRIPTION
    La matriz NUNCA se mantiene a mano. La fuente es el código real:
      - Controladores y rutas: análisis sintáctico con Roslyn (Pos.Architecture.Tests).
      - Protección/permiso/ámbito: reflexión sobre los tipos de comando/consulta de Pos.Application.
    La prueba AuthorizationMatrixTests.Matrix_RegenerationScript_CanWriteOutput escribe el documento
    cuando recibe la variable de entorno POS_AUTHORIZATION_MATRIX_OUT.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File ./scripts/generate-authorization-matrix.ps1
#>
[CmdletBinding()]
param(
    [string] $AdrPath = '',
    [string] $Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path

if ([string]::IsNullOrWhiteSpace($AdrPath)) {
    $AdrPath = Join-Path (Join-Path (Join-Path (Join-Path $repoRoot 'docs') 'architecture') 'adr') '0039-auditoria-autorizacion-roles-permisos.md'
}

$testProject = Join-Path (Join-Path (Join-Path $repoRoot 'tests') 'Pos.Architecture.Tests') 'Pos.Architecture.Tests.csproj'
$tempOutput = Join-Path ([System.IO.Path]::GetTempPath()) ("authorization-matrix-{0}.md" -f [Guid]::NewGuid().ToString('N'))

$beginMarker = '<!-- BEGIN AUTHORIZATION MATRIX -->'
$endMarker = '<!-- END AUTHORIZATION MATRIX -->'

if (-not (Test-Path -LiteralPath $AdrPath)) {
    throw "No se encontró el ADR: $AdrPath"
}

Write-Host "Compilando Pos.Architecture.Tests ($Configuration)..." -ForegroundColor Cyan
& dotnet build $testProject -c $Configuration --nologo -v quiet | Out-Null
if ($LASTEXITCODE -ne 0) { throw "La compilación falló con código $LASTEXITCODE." }

Write-Host 'Generando la matriz desde el código...' -ForegroundColor Cyan
$env:POS_AUTHORIZATION_MATRIX_OUT = $tempOutput
try {
    & dotnet test $testProject -c $Configuration --no-build --nologo `
        --filter 'FullyQualifiedName~Matrix_RegenerationScript_CanWriteOutput' | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "La prueba de regeneración falló con código $LASTEXITCODE." }
}
finally {
    Remove-Item Env:\POS_AUTHORIZATION_MATRIX_OUT -ErrorAction SilentlyContinue
}

if (-not (Test-Path -LiteralPath $tempOutput)) {
    throw 'La prueba no generó el archivo de matriz.'
}

$matrix = [System.IO.File]::ReadAllText($tempOutput).TrimEnd()
Remove-Item -LiteralPath $tempOutput -Force

$adr = [System.IO.File]::ReadAllText($AdrPath)
$begin = $adr.IndexOf($beginMarker, [System.StringComparison]::Ordinal)
$end = $adr.IndexOf($endMarker, [System.StringComparison]::Ordinal)
if ($begin -lt 0 -or $end -lt 0 -or $end -le $begin) {
    throw "El ADR no contiene los marcadores '$beginMarker' y '$endMarker'."
}

$head = $adr.Substring(0, $begin + $beginMarker.Length)
$tail = $adr.Substring($end)
$updated = $head + "`n`n" + $matrix + "`n`n" + $tail

$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText($AdrPath, $updated, $utf8NoBom)

Write-Host "Matriz incrustada en $AdrPath" -ForegroundColor Green
