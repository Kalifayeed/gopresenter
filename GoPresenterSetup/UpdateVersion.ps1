param (
    [Parameter(Mandatory=$true)]
    [string]$VdprojPath
)

if (-Not (Test-Path $VdprojPath)) {
    Write-Host "File not found: $VdprojPath"
    exit 1
}

$content = Get-Content $VdprojPath -Raw

# Find ProductVersion e.g. "ProductVersion" = "8:1.0.1"
if ($content -match '("ProductVersion"\s*=\s*"8:)(\d+)\.(\d+)\.(\d+)(")') {
    $major = $matches[2]
    $minor = $matches[3]
    $build = [int]$matches[4] + 1
    
    $newVersionStr = "${major}.${minor}.${build}"
    $newVersionLine = '${1}' + $newVersionStr + '${2}'
    
    $content = $content -replace '("ProductVersion"\s*=\s*"8:)\d+\.\d+\.\d+(")', $newVersionLine
    
    # Generate new ProductCode
    $newProductCode = [guid]::NewGuid().ToString('B').ToUpper()
    $content = $content -replace '("ProductCode"\s*=\s*"8:)\{[A-F0-9\-]+\}(")', "`$1${newProductCode}`$2"
    
    # Generate new PackageCode
    $newPackageCode = [guid]::NewGuid().ToString('B').ToUpper()
    $content = $content -replace '("PackageCode"\s*=\s*"8:)\{[A-F0-9\-]+\}(")', "`$1${newPackageCode}`$2"
    
    Set-Content -Path $VdprojPath -Value $content -NoNewline
    Write-Host "Updated $VdprojPath to version $newVersionStr with new ProductCode $newProductCode"
} else {
    Write-Host "Could not find ProductVersion in $VdprojPath"
}
