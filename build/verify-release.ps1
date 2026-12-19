<#
.SYNOPSIS
  The release gate for Windows programs. Asks Windows itself (Authenticode) about each file and writes a report.
  Exits with an error when any file is unsigned, changed after signing, signed by someone else, untrusted,
  without a timestamp, or does not match its expected SHA-256.

.EXAMPLE
  build/verify-release.ps1 -Publisher "BBTECH (M) SDN. BHD." -Files "dist\BBTech Laptop Tool.exe" -Report release-verification.md
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string[]] $Files,
    [Parameter(Mandatory)] [string] $Publisher,          # the organisation (O=) on the certificate, exactly
    [string] $Commit = '',
    [string] $Report = 'release-verification.md',
    [string] $ChecksumFile = '',                           # optional SHA256SUMS to compare against
    [switch] $AllowTestRoot                                # rehearsals only: the certificate is a throwaway one this machine was told to trust
)
$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($Publisher)) { throw 'The expected publisher is empty. Set the repository variable BBTECH_PUBLISHER.' }

function Get-NamePart([string] $subject, [string] $key) {
    $name = [System.Security.Cryptography.X509Certificates.X500DistinguishedName]::new($subject)
    foreach ($line in $name.Decode('UseNewLines, DoNotUsePlusSign') -split "`n") {
        $l = $line.Trim()
        if ($l.StartsWith("$key=", [StringComparison]::OrdinalIgnoreCase)) { return $l.Substring($key.Length + 1).Trim().Trim('"') }
    }
    return ''
}

$expected = @{}
if ($ChecksumFile) {
    foreach ($line in Get-Content $ChecksumFile) { if ($line -match '^([0-9a-fA-F]{64})\s+\*?(.+)$') { $expected[$Matches[2].Trim()] = $Matches[1].ToLowerInvariant() } }
}

$rows = @(); $failed = $false
foreach ($path in $Files) {
    if (-not (Test-Path -LiteralPath $path)) { throw "No such file: $path" }
    $item = Get-Item -LiteralPath $path
    $sig = Get-AuthenticodeSignature -LiteralPath $item.FullName
    $sha = (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $cert = $sig.SignerCertificate
    $org = if ($cert) { $o = Get-NamePart $cert.Subject 'O'; if ($o) { $o } else { Get-NamePart $cert.Subject 'CN' } } else { '' }
    $problems = @()
    if ($sig.Status -eq 'NotSigned' -or -not $cert) { $problems += 'not signed' }
    elseif ($sig.Status -ne 'Valid') { $problems += "Windows says: $($sig.Status) ($($sig.StatusMessage))" }
    if ($cert -and ($org.Trim() -ne $Publisher.Trim())) { $problems += "publisher is '$org', expected '$Publisher'" }
    if ($cert -and -not $sig.TimeStamperCertificate) { $problems += 'no timestamp' }
    if ($cert -and $cert.NotAfter -lt (Get-Date) -and -not $sig.TimeStamperCertificate) { $problems += 'certificate expired' }
    if ($cert -and -not $AllowTestRoot) {
        $chain = [System.Security.Cryptography.X509Certificates.X509Chain]::new()
        $chain.ChainPolicy.RevocationMode = 'Online'; $chain.ChainPolicy.RevocationFlag = 'ExcludeRoot'
        $chain.ChainPolicy.ApplicationPolicy.Add([System.Security.Cryptography.Oid]::new('1.3.6.1.5.5.7.3.3')) | Out-Null     # code signing
        if ($sig.TimeStamperCertificate) { $chain.ChainPolicy.VerificationFlags = 'IgnoreNotTimeValid' }
        if (-not $chain.Build($cert)) {
            $why = ($chain.ChainStatus | Where-Object { $_.Status -notin 'RevocationStatusUnknown', 'OfflineRevocation' } | ForEach-Object { $_.Status }) -join ', '
            if ($why) { $problems += "certificate chain: $why" }
        }
        $root = $chain.ChainElements[$chain.ChainElements.Count - 1].Certificate
        if ($root.Subject -eq $cert.Subject) { $problems += 'self-signed certificate' }
    }
    if ($expected.Count -gt 0) {
        if (-not $expected.ContainsKey($item.Name)) { $problems += 'not listed in the checksum file' }
        elseif ($expected[$item.Name] -ne $sha) { $problems += 'SHA-256 does not match the checksum file' }
    }
    if ($problems.Count -gt 0) { $failed = $true }
    $rows += [pscustomobject]@{
        File = $item.Name; Version = $item.VersionInfo.FileVersion; ProductVersion = $item.VersionInfo.ProductVersion
        Publisher = $org; Subject = if ($cert) { $cert.Subject } else { '' }; Issuer = if ($cert) { $cert.Issuer } else { '' }
        Thumbprint = if ($cert) { $cert.Thumbprint } else { '' }; ValidUntil = if ($cert) { $cert.NotAfter.ToUniversalTime().ToString('yyyy-MM-dd') } else { '' }
        Signature = [string]$sig.Status; Timestamp = if ($sig.TimeStamperCertificate) { "yes ($(Get-NamePart $sig.TimeStamperCertificate.Subject 'CN'))" } else { 'NO' }
        Sha256 = $sha; Result = if ($problems.Count -eq 0) { 'PASS' } else { 'FAIL: ' + ($problems -join '; ') }
    }
}

$out = @("# Release verification", "", "Checked by Windows (Authenticode) on $((Get-Date).ToUniversalTime().ToString('yyyy-MM-dd HH:mm')) UTC. Expected publisher: **$Publisher**." + $(if ($Commit) { " Build commit: ``$Commit``." } else { '' }),
    $(if ($AllowTestRoot) { '', '> REHEARSAL: signed with a throwaway test certificate. Not a release.' } else { '' }), "")
foreach ($r in $rows) {
    $out += "## $($r.File)", "", "| | |", "|---|---|",
        "| File version | $($r.Version) ($($r.ProductVersion)) |", "| Publisher | $($r.Publisher) |", "| Certificate subject | $($r.Subject) |", "| Issued by | $($r.Issuer) |",
        "| Certificate thumbprint | $($r.Thumbprint) |", "| Certificate valid until | $($r.ValidUntil) |", "| Signature status | $($r.Signature) |", "| Timestamp | $($r.Timestamp) |",
        "| SHA-256 | ``$($r.Sha256)`` |", "| Result | **$($r.Result)** |", ""
}
$out += "A valid signature tells Windows who published the file and that it was not changed. It does not by itself remove the Microsoft Defender SmartScreen notice: that depends on the reputation Microsoft has for the publisher and the file."
Set-Content -LiteralPath $Report -Value $out -Encoding utf8
$rows | Format-List File, Version, Publisher, Signature, Timestamp, Sha256, Result
if ($failed) { Write-Error 'RELEASE VERIFICATION FAILED. These files must not be published.'; exit 1 }
'All files passed.'
