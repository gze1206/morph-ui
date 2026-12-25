$ErrorActionPreference = 'Stop'
if (-not [OperatingSystem]::IsWindows() -or $env:CI -or $env:GH164_CERTIFICATE_EXPERIMENT -ne '1') { throw 'Requires Windows, explicit GH164_CERTIFICATE_EXPERIMENT=1 and no CI' }
$name = 'morph-gh164-test-' + [guid]::NewGuid().ToString('N')
$key = $null
$ec = $null
$cert = $null
$store = $null
$added = $false
$storeOpen = $false
$exportDenied = $false
$certificateRemaining = $false
$cleanupFailed = $false
try {
    $params = [System.Security.Cryptography.CngKeyCreationParameters]::new()
    $params.KeyCreationOptions = [System.Security.Cryptography.CngKeyCreationOptions]::MachineKey
    $params.ExportPolicy = [System.Security.Cryptography.CngExportPolicies]::None
    try {
        $key = [System.Security.Cryptography.CngKey]::Create([System.Security.Cryptography.CngAlgorithm]::ECDsaP256, $name, $params)
        'MACHINE_KEY_CREATED'
    } catch {
        'MACHINE_KEY_CREATE_FAILED: ' + $_.Exception.GetBaseException().GetType().FullName + ': ' + $_.Exception.GetBaseException().Message
    }
    if ($key) {
        $ec = [System.Security.Cryptography.ECDsaCng]::new($key)
        $request = [System.Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=morph-gh164-test', $ec, [System.Security.Cryptography.HashAlgorithmName]::SHA256)
        $cert = $request.CreateSelfSigned([DateTimeOffset]::UtcNow.AddMinutes(-1), [DateTimeOffset]::UtcNow.AddMinutes(10))
        $store = [System.Security.Cryptography.X509Certificates.X509Store]::new([System.Security.Cryptography.X509Certificates.StoreName]::My, [System.Security.Cryptography.X509Certificates.StoreLocation]::LocalMachine)
        try {
            $store.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
            $storeOpen = $true
            $store.Add($cert)
            $added = $true
            'MACHINE_CERT_ADDED'
        } catch { 'MACHINE_CERT_ADD_FAILED: ' + $_.Exception.GetBaseException().GetType().FullName + ': ' + $_.Exception.GetBaseException().Message }
        try { $key.Export([System.Security.Cryptography.CngKeyBlobFormat]::Pkcs8PrivateBlob) | Out-Null; 'PRIVATE_EXPORT_SUCCEEDED' } catch { $exportDenied = $true; 'PRIVATE_EXPORT_FAILED: ' + $_.Exception.GetBaseException().GetType().FullName }
    }
} finally {
    if ($storeOpen -and $cert) {
        try {
            $matches = $store.Certificates.Find([System.Security.Cryptography.X509Certificates.X509FindType]::FindByThumbprint, $cert.Thumbprint, $false)
            foreach ($match in $matches) { $store.Remove($match); $match.Dispose() }
            $certificateRemaining = $store.Certificates.Find([System.Security.Cryptography.X509Certificates.X509FindType]::FindByThumbprint, $cert.Thumbprint, $false).Count -ne 0
            'MACHINE_CERT_REMAINS: ' + $certificateRemaining
        } catch { $cleanupFailed = $true; 'MACHINE_CERT_CLEANUP_FAILED: ' + $_.Exception.GetBaseException().GetType().FullName }
    }
    if ($store) { try { $store.Close(); $store.Dispose() } catch { $cleanupFailed = $true; 'MACHINE_STORE_CLOSE_FAILED: ' + $_.Exception.GetBaseException().GetType().FullName } }
    if ($cert) { try { $cert.Dispose() } catch { $cleanupFailed = $true; 'CERT_DISPOSE_FAILED: ' + $_.Exception.GetBaseException().GetType().FullName } }
    if ($key) {
        try { $key.Delete(); 'MACHINE_KEY_DELETED' } catch { $cleanupFailed = $true; 'MACHINE_KEY_DELETE_FAILED: ' + $_.Exception.GetBaseException().GetType().FullName }
    }
    if ($ec) { try { $ec.Dispose() } catch { $cleanupFailed = $true; 'KEY_HANDLE_CLOSE_FAILED: ' + $_.Exception.GetBaseException().GetType().FullName } }
    try {
        $remaining = [System.Security.Cryptography.CngKey]::Exists($name, [System.Security.Cryptography.CngProvider]::MicrosoftSoftwareKeyStorageProvider, [System.Security.Cryptography.CngKeyOpenOptions]::MachineKey)
        'MACHINE_KEY_REMAINS: ' + $remaining
    } catch { $cleanupFailed = $true; 'MACHINE_KEY_QUERY_FAILED: ' + $_.Exception.GetBaseException().GetType().FullName }
}
if (-not $added -or -not $exportDenied -or $certificateRemaining -or $remaining -or $cleanupFailed) { exit 1 }
