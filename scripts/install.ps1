# Installs or updates UsageAI for Windows from the latest GitHub release:
#
#   irm https://raw.githubusercontent.com/VladiKogan/UsageAI/main/scripts/install.ps1 | iex
#
# It downloads the release's Setup.exe, checks it against the SHA-256 published beside it and
# against the UsageAI release key's signature, runs Setup silently (Windows asks for
# administrator approval), and starts UsageAI. Running it again updates to the newest release.
# Works in Windows PowerShell 5.1 and PowerShell 7.
#
# Run as a file, `-DownloadOnly` stops after the download and its checks, without installing.

param(
    [switch]$DownloadOnly
)

function Install-UsageAI {
    param([switch]$DownloadOnly)

    $ErrorActionPreference = 'Stop'
    $repository = 'VladiKogan/UsageAI'
    $appId = '{B1C6D9E4-6F5B-4E7B-9C2A-6E7B7F6B9B1D}_is1'

    # The public half of the release key (ECDSA P-256, X then Y); the app carries the same one as
    # UpdateInstaller.ReleasePublicKey. The private half is not on GitHub, so someone who can
    # edit a release still cannot publish an installer this script runs.
    $releaseKey = '3iNO0IJ6ZVG/ZNKSkB+weD3hKl60fiRlt0H+HqrdlGOswHrQt1dlshCUSKBf4WrpiRaflwGiBNMdC8ttR1Kunw=='

    # Installers published before releases were signed, accepted by their exact SHA-256 instead.
    $unsignedReleases = @{
        'UsageAI-0.21.0-Setup.exe' = '0daf7450c5e26f3621cc142d3a58b99783c02d5fd0441184ccc391c6e38e42fa'
    }

    if ($env:OS -ne 'Windows_NT' -or -not [Environment]::Is64BitOperatingSystem) {
        throw 'UsageAI needs 64-bit Windows 10 or 11.'
    }

    # Windows PowerShell 5.1 may still default to TLS 1.0, which GitHub refuses.
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    $headers = @{ 'User-Agent' = 'UsageAI-install-script'; 'Accept' = 'application/vnd.github+json' }

    Write-Host 'Finding the latest UsageAI release...'
    $release = Invoke-RestMethod -Uri "https://api.github.com/repos/$repository/releases/latest" -Headers $headers
    $setup = $release.assets | Where-Object { $_.name -match '^UsageAI-[0-9][0-9A-Za-z.+-]*-Setup\.exe$' } | Select-Object -First 1
    if (-not $setup) {
        throw "Release $($release.tag_name) has no Setup.exe. Download UsageAI from https://github.com/$repository/releases instead."
    }

    $checksum = $release.assets | Where-Object { $_.name -eq "$($setup.name).sha256" } | Select-Object -First 1
    if (-not $checksum) {
        throw "Release $($release.tag_name) has no checksum for $($setup.name), so it is not installed."
    }

    $signature = $release.assets | Where-Object { $_.name -eq "$($setup.name).sig" } | Select-Object -First 1
    if (-not $signature -and -not $unsignedReleases.ContainsKey($setup.name)) {
        throw "Release $($release.tag_name) has no signature for $($setup.name), so it is not installed."
    }

    # Only files from this repository's own releases are downloaded.
    $prefix = "https://github.com/$repository/releases/download/"
    $addresses = @($setup.browser_download_url, $checksum.browser_download_url)
    if ($signature) {
        $addresses += $signature.browser_download_url
    }

    foreach ($url in $addresses) {
        if (-not $url.StartsWith($prefix, [StringComparison]::Ordinal)) {
            throw "Unexpected download address: $url"
        }
    }

    # A published text file's first run of characters matching a pattern, whether the web cmdlet
    # hands it back as text or as bytes.
    function Read-Published($url, $pattern) {
        $content = (Invoke-WebRequest -Uri $url -UseBasicParsing -Headers $headers).Content
        if ($content -is [byte[]]) {
            $content = [Text.Encoding]::ASCII.GetString($content)
        }

        return ([string]$content -split '\s+' | Where-Object { $_ -match $pattern } | Select-Object -First 1)
    }

    $folder = Join-Path ([IO.Path]::GetTempPath()) ("UsageAI-install-" + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $folder | Out-Null
    $installer = Join-Path $folder $setup.name
    $progress = $ProgressPreference
    $held = $null
    try {
        # The progress bar slows Invoke-WebRequest down many times over in Windows PowerShell.
        $ProgressPreference = 'SilentlyContinue'
        Write-Host "Downloading $($setup.name)..."
        Invoke-WebRequest -Uri $setup.browser_download_url -OutFile $installer -UseBasicParsing -Headers $headers
        $expected = Read-Published $checksum.browser_download_url '^[0-9A-Fa-f]{64}$'
        if (-not $expected) {
            throw "The checksum file for $($setup.name) holds no SHA-256 value."
        }

        # The download folder is the user's own, so the file is checked through a handle that
        # stays open until Setup has finished: while it is held nothing else can write to the
        # file, replace it, rename it or delete it, and Windows can still start it.
        $held = [IO.File]::Open($installer, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
        $actual = (Get-FileHash -InputStream $held -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($actual -ne $expected.ToLowerInvariant()) {
            throw "$($setup.name) does not match its published SHA-256, so it was not run."
        }

        if ($signature) {
            $signed = $false
            $signatureText = Read-Published $signature.browser_download_url '^[A-Za-z0-9+/]{86}==$'
            if ($signatureText) {
                # BCRYPT_ECCKEY_BLOB for a P-256 public key: "ECS1", the coordinate length, X, Y.
                $blob = [byte[]](0x45, 0x43, 0x53, 0x31, 0x20, 0, 0, 0) + [Convert]::FromBase64String($releaseKey)
                $key = [Security.Cryptography.CngKey]::Import($blob, [Security.Cryptography.CngKeyBlobFormat]::EccPublicBlob)
                $verifier = New-Object Security.Cryptography.ECDsaCng $key
                try {
                    # The name is signed with the hash, so an installer signed as one version is
                    # refused under another version's name.
                    $message = [Text.Encoding]::ASCII.GetBytes("$actual  $($setup.name)")
                    $signed = $verifier.VerifyData(
                        $message,
                        [Convert]::FromBase64String($signatureText),
                        [Security.Cryptography.HashAlgorithmName]::SHA256)
                }
                finally {
                    $verifier.Dispose()
                    $key.Dispose()
                }
            }

            if (-not $signed) {
                throw "$($setup.name) is not signed by the UsageAI release key, so it was not run."
            }
        }
        elseif ($actual -ne $unsignedReleases[$setup.name]) {
            throw "$($setup.name) is not the installer UsageAI published under that name, so it was not run."
        }

        Write-Host $(if ($signature) { 'Checksum and signature verified.' } else { 'Checksum verified.' })
        if ($DownloadOnly) {
            Write-Host "Downloaded to $installer (not installed)."
            return
        }

        Write-Host "Installing UsageAI $($release.tag_name.TrimStart('v')). Approve the Windows prompt to continue..."
        $process = Start-Process -FilePath $installer -Wait -PassThru -ArgumentList @(
            '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-', '/CLOSEAPPLICATIONS', '/RESTARTAPPLICATIONS')
        if ($process.ExitCode -ne 0) {
            throw "Setup stopped with exit code $($process.ExitCode). UsageAI was not installed or updated."
        }

        # A silent install does not start the app; start it unless Setup already restarted it.
        $location = $null
        foreach ($root in @('HKLM:', 'HKCU:')) {
            foreach ($view in @('SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall', 'SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall')) {
                $key = Join-Path "$root\$view" $appId
                if (-not $location -and (Test-Path $key)) {
                    $location = (Get-ItemProperty -Path $key).InstallLocation
                }
            }
        }

        $exe = if ($location) { Join-Path $location 'UsageAI.exe' } else { $null }
        if ($exe -and (Test-Path $exe)) {
            if (-not (Get-Process -Name 'UsageAI' -ErrorAction SilentlyContinue)) {
                $elevated = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
                    [Security.Principal.WindowsBuiltInRole]::Administrator)
                if ($elevated) {
                    # Started through Explorer, UsageAI runs as the signed-in user without
                    # administrator rights. Started from this elevated shell it would keep them,
                    # and so would every provider CLI it later runs from the user's PATH.
                    Start-Process -FilePath (Join-Path $env:SystemRoot 'explorer.exe') -ArgumentList "`"$exe`""
                }
                else {
                    Start-Process -FilePath $exe
                }
            }

            Write-Host 'UsageAI is installed and running in the tray. Click its icon to open it.'
        }
        else {
            Write-Host 'UsageAI is installed. Start it from the Start menu.'
        }
    }
    finally {
        $ProgressPreference = $progress
        if ($held) {
            $held.Dispose()
        }

        if (-not $DownloadOnly) {
            Remove-Item -Path $folder -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

Install-UsageAI -DownloadOnly:$DownloadOnly
