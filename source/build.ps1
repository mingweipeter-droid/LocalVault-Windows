$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
    $wm = Join-Path $env:WINDIR 'System32\WinMetadata'
    $fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
    $flags = @(
        '/nologo', '/codepage:65001', '/optimize+', '/target:winexe', '/out:LocalVault.exe',
        '/r:System.Runtime.dll', '/r:System.Runtime.WindowsRuntime.dll', '/r:System.IO.Compression.dll', '/r:System.Data.dll',
        '/r:System.Xaml.dll', '/r:System.Web.Extensions.dll', '/r:Microsoft.VisualBasic.dll',
        "/r:$fw\WPF\WindowsBase.dll", "/r:$fw\WPF\PresentationCore.dll", "/r:$fw\WPF\PresentationFramework.dll",
        "/r:$wm\Windows.Foundation.winmd", "/r:$wm\Windows.Globalization.winmd",
        "/r:$wm\Windows.Media.winmd", "/r:$wm\Windows.Graphics.winmd", "/r:$wm\Windows.Storage.winmd",
        '/r:excelLib\ExcelDataReader.dll', '/r:excelLib\ExcelNumberFormat.dll',
        '/resource:excelLib\ExcelDataReader.dll,ExcelDataReader.dll',
        '/resource:excelLib\ExcelNumberFormat.dll,ExcelNumberFormat.dll',
        '/resource:Theme.xaml,Theme.xaml'
    )
    $files = @(
        'IntakeBox.cs', 'CardParser.cs', 'NativeOcr.cs', 'CardPhoto.cs', 'EmbossedReader.cs', 'SignatureStrip.cs', 'WorkbookImport.cs', 'Desk.cs', 'Editor.cs',
        'Intake.cs', 'SmartParser.cs', 'SmartTable.cs', 'Vault.cs', 'Windows.cs',
        'ReverseReader.cs', 'ExpiryReader.cs', 'ReliefDate.cs'
    )
    & "$fw\csc.exe" @flags @files
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
} finally {
    Pop-Location
}

