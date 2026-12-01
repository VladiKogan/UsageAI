using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace UsageAI.Services;

internal sealed class UpdateInstallException(string message) : Exception(message);

/// <summary>
/// An installer that passed its checks, held open so it stays the file that was checked. The
/// handle shares reading only: until it is disposed no other process can write to the file,
/// delete it or rename it, and Windows can still start it. The download folder is the user's
/// own, so without the handle anything running as the user could swap the file between the
/// check and the elevation prompt.
/// </summary>
internal sealed class VerifiedInstaller : IDisposable
{
    private readonly FileStream? _pin;

    internal VerifiedInstaller(string path, FileStream? pin = null)
    {
        Path = path;
        _pin = pin;
    }

    public string Path { get; }

    public void Dispose() => _pin?.Dispose();
}

/// <summary>
/// Downloads the exact installer assets advertised by the pinned UsageAI GitHub repository,
/// follows only GitHub's known release-asset redirects, and verifies the published SHA-256 and
/// the release key's signature before allowing Windows to execute the installer.
/// </summary>
internal static class UpdateInstaller
{
    internal const long MaximumInstallerBytes = 128L * 1024 * 1024;
    internal const int MaximumChecksumBytes = 4_096;
    internal const int MaximumSignatureBytes = 4_096;

    /// <summary>
    /// The public half of the release key (ECDSA P-256, X then Y), which scripts\sign-release.ps1
    /// signs every installer with. The private half is never in the repository or on GitHub, so
    /// someone who can edit a release still cannot make an installer this copy accepts.
    /// scripts\install.ps1 carries the same key.
    /// </summary>
    internal const string ReleasePublicKey =
        "3iNO0IJ6ZVG/ZNKSkB+weD3hKl60fiRlt0H+HqrdlGOswHrQt1dlshCUSKBf4WrpiRaflwGiBNMdC8ttR1Kunw==";

    private const int SignatureBytes = 64;

    private const int MaximumRedirects = 5;
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(5);
    private static readonly HttpClient SharedClient = SecureHttp.CreateClient(DownloadTimeout);
    private static readonly HashSet<string> AllowedDownloadHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
    };

    /// <summary>
    /// The installer's arguments. Setup runs without a window of its own, because the app shows
    /// the update's progress itself; error messages still appear. Restart Manager closes the
    /// running copy and reopens the new one, and /NORESTART keeps a very silent setup from
    /// rebooting Windows unasked if a file ever had to wait for a restart.
    /// </summary>
    internal const string InstallerArguments = "/VERYSILENT /NORESTART /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS";

    public static async Task<VerifiedInstaller> DownloadAndVerifyAsync(
        UpdateRelease release,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(DownloadTimeout);
        return await DownloadAndVerifyAsync(
            release,
            SharedClient,
            AppPaths.UpdateDirectory,
            timeout.Token,
            progress);
    }

    /// <param name="progress">Receives the share of the installer downloaded so far, 0 to 1.</param>
    /// <param name="releasePublicKey">The key the signature must match; the release key unless a check supplies its own.</param>
    internal static async Task<VerifiedInstaller> DownloadAndVerifyAsync(
        UpdateRelease release,
        HttpClient client,
        string updateDirectory,
        CancellationToken cancellationToken,
        IProgress<double>? progress = null,
        string? releasePublicKey = null)
    {
        ArgumentNullException.ThrowIfNull(release);
        ArgumentNullException.ThrowIfNull(client);

        var installer = release.Installer;
        var checksum = release.Checksum;
        var signature = release.Signature;
        if (installer is null || checksum is null || signature is null)
        {
            throw new UpdateInstallException("This release does not include a verifiable Windows installer.");
        }

        if (installer.Size is <= 0 or > MaximumInstallerBytes ||
            checksum.Size is <= 0 or > MaximumChecksumBytes ||
            signature.Size is <= 0 or > MaximumSignatureBytes)
        {
            throw new UpdateInstallException("The published update has an unexpected size.");
        }

        Directory.CreateDirectory(updateDirectory);
        var finalPath = Path.Combine(
            Path.GetFullPath(updateDirectory),
            $"UsageAI-{release.Version}-Setup-{Guid.NewGuid():N}.exe");
        var partialPath = $"{finalPath}.partial";

        FileStream? pin = null;
        try
        {
            var checksumBytes = await DownloadBytesAsync(
                client,
                checksum,
                MaximumChecksumBytes,
                cancellationToken);
            var expectedHash = ParseChecksum(checksumBytes, installer.Name);
            var signatureBytes = ParseSignature(await DownloadBytesAsync(
                client,
                signature,
                MaximumSignatureBytes,
                cancellationToken));

            await DownloadFileAsync(client, installer, partialPath, progress, cancellationToken);
            File.Move(partialPath, finalPath);

            // Checked through the handle that stays open: once it is held nothing else can
            // change the file, so what is hashed here is what Windows is later asked to run.
            // Someone already holding the file open for writing makes this open fail instead.
            pin = new FileStream(
                finalPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 81_920,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            var actualHash = await SHA256.HashDataAsync(pin, cancellationToken);
            if (!CryptographicOperations.FixedTimeEquals(expectedHash, actualHash))
            {
                throw new UpdateInstallException("The downloaded installer failed its SHA-256 verification.");
            }

            if (!IsSignedByReleaseKey(actualHash, installer.Name, signatureBytes, releasePublicKey ?? ReleasePublicKey))
            {
                throw new UpdateInstallException("The downloaded installer is not signed by the UsageAI release key.");
            }

            var verified = new VerifiedInstaller(finalPath, pin);
            pin = null;
            return verified;
        }
        catch (UpdateInstallException)
        {
            pin?.Dispose();
            DeleteBestEffort(partialPath);
            DeleteBestEffort(finalPath);
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException
                                              or IOException
                                              or UnauthorizedAccessException
                                              or OperationCanceledException
                                              or CryptographicException)
        {
            pin?.Dispose();
            DeleteBestEffort(partialPath);
            DeleteBestEffort(finalPath);
            throw new UpdateInstallException("The update could not be downloaded and verified.");
        }
    }

    /// <summary>
    /// True when <paramref name="signature"/> is the key's signature over the installer's
    /// checksum line, <c>&lt;lower-case SHA-256&gt;  &lt;file name&gt;</c>. The name is part of
    /// what is signed, so an installer signed as one version is refused under another's name.
    /// </summary>
    internal static bool IsSignedByReleaseKey(
        ReadOnlySpan<byte> installerHash,
        string installerName,
        ReadOnlySpan<byte> signature,
        string publicKey)
    {
        try
        {
            var point = Convert.FromBase64String(publicKey);
            if (point.Length != SignatureBytes || signature.Length != SignatureBytes)
            {
                return false;
            }

            using var key = ECDsa.Create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = point[..(SignatureBytes / 2)], Y = point[(SignatureBytes / 2)..] },
            });
            var message = Encoding.ASCII.GetBytes(
                $"{Convert.ToHexString(installerHash).ToLowerInvariant()}  {installerName}");
            return key.VerifyData(message, signature, HashAlgorithmName.SHA256);
        }
        catch (Exception exception) when (
            exception is FormatException or CryptographicException or PlatformNotSupportedException)
        {
            // A key that is not a point on the curve verifies nothing; Windows reports one as
            // an unsupported curve rather than a cryptographic error.
            return false;
        }
    }

    /// <summary>
    /// Starts the verified installer elevated and returns it, so its exit can be watched. Keep
    /// <paramref name="installer"/> undisposed until the installer exits: Setup reads its files
    /// out of the same executable while it runs.
    /// </summary>
    public static Process Launch(VerifiedInstaller installer) => Launch(installer.Path, Process.Start);

    internal static Process Launch(
        string installerPath,
        Func<ProcessStartInfo, Process?> startProcess)
    {
        var fullPath = Path.GetFullPath(installerPath);
        if (!Path.IsPathFullyQualified(fullPath) ||
            !File.Exists(fullPath) ||
            !Path.GetExtension(fullPath).Equals(".exe", StringComparison.OrdinalIgnoreCase))
        {
            throw new UpdateInstallException("The verified update installer is no longer available.");
        }

        Process? process;
        try
        {
            process = startProcess(new ProcessStartInfo
            {
                FileName = fullPath,
                Arguments = InstallerArguments,
                UseShellExecute = true,
                Verb = "runas",
            });
        }
        catch (System.ComponentModel.Win32Exception exception)
        {
            throw new UpdateInstallException(
                exception.NativeErrorCode == 1223
                    ? "The update installation was cancelled."
                    : "Windows could not start the update installer.");
        }

        return process ?? throw new UpdateInstallException("Windows could not start the update installer.");
    }

    private static async Task<byte[]> DownloadBytesAsync(
        HttpClient client,
        UpdateAsset asset,
        int maximumBytes,
        CancellationToken cancellationToken)
    {
        using var response = await SendFollowingSafeRedirectsAsync(client, asset.DownloadUrl, cancellationToken);
        EnsureSuccessfulResponse(response, asset.Size, maximumBytes);
        await using var content = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var memory = new MemoryStream((int)Math.Min(asset.Size, maximumBytes));
        var buffer = new byte[4096];
        while (true)
        {
            var read = await content.ReadAsync(buffer, cancellationToken);
            if (read == 0)
            {
                break;
            }

            if (memory.Length + read > maximumBytes)
            {
                throw new UpdateInstallException("A published update file is unexpectedly large.");
            }

            await memory.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }

        if (memory.Length != asset.Size)
        {
            throw new UpdateInstallException("A published update file download was incomplete.");
        }

        return memory.ToArray();
    }

    private static async Task DownloadFileAsync(
        HttpClient client,
        UpdateAsset asset,
        string destinationPath,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        using var response = await SendFollowingSafeRedirectsAsync(client, asset.DownloadUrl, cancellationToken);
        EnsureSuccessfulResponse(response, asset.Size, MaximumInstallerBytes);
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var destination = new FileStream(
            destinationPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 81_920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        var buffer = new byte[81_920];
        long written = 0;
        while (true)
        {
            var read = await source.ReadAsync(buffer, cancellationToken);
            if (read == 0)
            {
                break;
            }

            written += read;
            if (written > asset.Size || written > MaximumInstallerBytes)
            {
                throw new UpdateInstallException("The downloaded installer is larger than advertised.");
            }

            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            progress?.Report(written / (double)asset.Size);
        }

        if (written != asset.Size)
        {
            throw new UpdateInstallException("The installer download was incomplete.");
        }

        await destination.FlushAsync(cancellationToken);
    }

    private static async Task<HttpResponseMessage> SendFollowingSafeRedirectsAsync(
        HttpClient client,
        Uri initialUri,
        CancellationToken cancellationToken)
    {
        var currentUri = initialUri;
        for (var redirects = 0; redirects <= MaximumRedirects; redirects++)
        {
            ValidateDownloadUri(currentUri);
            using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
            request.Headers.UserAgent.ParseAdd(AppIdentity.UserAgent);
            var response = await client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);

            if (!IsRedirect(response.StatusCode))
            {
                return response;
            }

            var location = response.Headers.Location;
            response.Dispose();
            if (location is null || redirects == MaximumRedirects)
            {
                throw new UpdateInstallException("GitHub returned an invalid update download redirect.");
            }

            currentUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
        }

        throw new UpdateInstallException("GitHub returned too many update download redirects.");
    }

    private static void ValidateDownloadUri(Uri uri)
    {
        if (!uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !AllowedDownloadHosts.Contains(uri.Host) ||
            !string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new UpdateInstallException("GitHub returned an unsafe update download address.");
        }
    }

    private static void EnsureSuccessfulResponse(
        HttpResponseMessage response,
        long expectedBytes,
        long maximumBytes)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw new UpdateInstallException("GitHub did not return the requested update file.");
        }

        if (response.Content.Headers.ContentLength is { } length &&
            (length != expectedBytes || length > maximumBytes))
        {
            throw new UpdateInstallException("The update download size does not match the release metadata.");
        }
    }

    /// <summary>The 64-byte signature a <c>.sig</c> asset holds as Base64 text.</summary>
    private static byte[] ParseSignature(byte[] contents)
    {
        if (contents.Any(value => value > 0x7f))
        {
            throw new UpdateInstallException("The published signature is invalid.");
        }

        try
        {
            var signature = Convert.FromBase64String(Encoding.ASCII.GetString(contents).Trim());
            return signature.Length == SignatureBytes
                ? signature
                : throw new UpdateInstallException("The published signature is invalid.");
        }
        catch (FormatException)
        {
            throw new UpdateInstallException("The published signature is invalid.");
        }
    }

    private static byte[] ParseChecksum(byte[] contents, string expectedFileName)
    {
        if (contents.Any(value => value > 0x7f))
        {
            throw new UpdateInstallException("The published checksum is invalid.");
        }

        var text = Encoding.ASCII.GetString(contents).Trim();
        var parts = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 ||
            !parts[1].TrimStart('*').Equals(expectedFileName, StringComparison.Ordinal) ||
            parts[0].Length != 64)
        {
            throw new UpdateInstallException("The published checksum is invalid.");
        }

        try
        {
            return Convert.FromHexString(parts[0]);
        }
        catch (FormatException)
        {
            throw new UpdateInstallException("The published checksum is invalid.");
        }
    }

    private static bool IsRedirect(HttpStatusCode statusCode) => statusCode is
        HttpStatusCode.MovedPermanently or
        HttpStatusCode.Found or
        HttpStatusCode.SeeOther or
        HttpStatusCode.TemporaryRedirect or
        HttpStatusCode.PermanentRedirect;

    private static void DeleteBestEffort(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
