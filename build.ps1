$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$references = @('System', 'System.Core', 'System.Xaml', 'System.Xml', 'System.Xml.Linq', 'System.IO.Compression', 'System.Windows.Forms', 'System.Drawing')
$options = @('/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/codepage:65001', '/win32manifest:app.manifest', '/resource:Reader.xaml,Reader.xaml', '/out:Shujian.exe')
foreach ($name in $references) { $options += "/reference:$framework\$name.dll" }
foreach ($name in @('WindowsBase', 'PresentationCore', 'PresentationFramework')) { $options += "/reference:$framework\WPF\$name.dll" }
Push-Location $PSScriptRoot
try {
    $sources = Get-ChildItem -LiteralPath src -Filter *.cs | ForEach-Object FullName
    & "$framework\csc.exe" @options @sources
    if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE)." }
    Write-Host "Built $PSScriptRoot\Shujian.exe"
} finally { Pop-Location }
