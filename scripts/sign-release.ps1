# Signs UsageAI release files with the release key, or makes that key.
#
#   .\scripts\sign-release.ps1 -KeyPath <key file> -File <Setup.exe>, <portable.exe>
#   .\scripts\sign-release.ps1 -KeyPath <new key file> -NewKey
#
# The app and scripts\install.ps1 refuse an installer whose signature does not match the public
# key they carry, so a release edited by anyone without the key file is never installed. The
# signature covers the file's SHA-256 and its name ("<hex>  <name>", the line in its .sha256
# file), so a signed installer cannot be republished under another version's name.
#
# The key is an ECDSA P-256 key; a signature is its 64-byte r||s, written as Base64 to
# "<file>.sig". Keep the key file off this repository and off GitHub, and keep a backup:
# without it no later release can be installed from inside the app. Replacing the key means
# changing ReleasePublicKey in Services\UpdateInstaller.cs and $releaseKey in
# scripts\install.ps1, and copies released before the change cannot verify releases signed
# after it. Works in Windows PowerShell 5.1 and PowerShell 7.

param(
    [Parameter(Mandatory = $true)]
    [string]$KeyPath,

    [string[]]$File = @(),

    [switch]$NewKey
)

$ErrorActionPreference = 'Stop'

# BCRYPT_ECCKEY_BLOB: a 4-byte magic and a 4-byte coordinate length, then X, Y and (private) D.
$coordinateBytes = 32
$headerBytes = 8

function Get-PublicKeyText([byte[]]$privateBlob) {
    $publicKey = New-Object byte[] (2 * $coordinateBytes)
    [Array]::Copy($privateBlob, $headerBytes, $publicKey, 0, $publicKey.Length)
    return [Convert]::ToBase64String($publicKey)
}

if ($NewKey) {
    if ($File.Count -gt 0) {
        throw 'Make the key first, then sign with it in a second call.'
    }

    if (Test-Path -LiteralPath $KeyPath) {
        throw "$KeyPath already exists. A release key is never overwritten; choose another path."
    }

    $creation = New-Object Security.Cryptography.CngKeyCreationParameters
    $creation.ExportPolicy = [Security.Cryptography.CngExportPolicies]::AllowPlaintextExport
    $created = [Security.Cryptography.CngKey]::Create([Security.Cryptography.CngAlgorithm]::ECDsaP256, $null, $creation)
    try {
        $blob = $created.Export([Security.Cryptography.CngKeyBlobFormat]::EccPrivateBlob)
    }
    finally {
        $created.Dispose()
    }

    $folder = Split-Path -Parent ([IO.Path]::GetFullPath($KeyPath))
    New-Item -ItemType Directory -Path $folder -Force | Out-Null
    [IO.File]::WriteAllText([IO.Path]::GetFullPath($KeyPath), [Convert]::ToBase64String($blob))

    # Only this account may read the key: inherited entries for other accounts are dropped.
    $acl = New-Object Security.AccessControl.FileSecurity
    $acl.SetAccessRuleProtection($true, $false)
    $acl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule(
        [Security.Principal.WindowsIdentity]::GetCurrent().User,
        [Security.AccessControl.FileSystemRights]::FullControl,
        [Security.AccessControl.AccessControlType]::Allow)))
    [IO.File]::SetAccessControl([IO.Path]::GetFullPath($KeyPath), $acl)

    Write-Host "Release key written to $KeyPath. Back it up and keep it out of the repository."
    Write-Host 'Public key, for ReleasePublicKey in Services\UpdateInstaller.cs and $releaseKey in scripts\install.ps1:'
    Write-Output (Get-PublicKeyText $blob)
    return
}

if ($File.Count -eq 0) {
    throw 'Name the files to sign with -File, or make a key with -NewKey.'
}

$privateBlob = [Convert]::FromBase64String(([IO.File]::ReadAllText([IO.Path]::GetFullPath($KeyPath))).Trim())
$key = [Security.Cryptography.CngKey]::Import($privateBlob, [Security.Cryptography.CngKeyBlobFormat]::EccPrivateBlob)
$signer = New-Object Security.Cryptography.ECDsaCng $key
try {
    foreach ($path in $File) {
        $item = Get-Item -LiteralPath $path
        $hash = (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        $message = [Text.Encoding]::ASCII.GetBytes("$hash  $($item.Name)")
        $signature = $signer.SignData($message, [Security.Cryptography.HashAlgorithmName]::SHA256)
        if (-not $signer.VerifyData($message, $signature, [Security.Cryptography.HashAlgorithmName]::SHA256)) {
            throw "The signature made for $($item.Name) does not verify."
        }

        [IO.File]::WriteAllText("$($item.FullName).sig", [Convert]::ToBase64String($signature))
        Write-Host "Signed $($item.Name) -> $($item.Name).sig"
    }

    Write-Host "Public key: $(Get-PublicKeyText $privateBlob)"
}
finally {
    $signer.Dispose()
    $key.Dispose()
}
