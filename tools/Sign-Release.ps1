# Use an offline CNG signer. This script never exports private key material.
[CmdletBinding(DefaultParameterSetName='Sign')]
param(
    [Parameter(Mandatory)][Security.Cryptography.ECDsaCng]$SigningKey,
    [Parameter(Mandatory,ParameterSetName='Pin')][switch]$ShowPublicKey,
    [Parameter(Mandatory,ParameterSetName='Sign')][string]$Package,
    [Parameter(Mandatory,ParameterSetName='Sign')][version]$Version,
    [Parameter(ParameterSetName='Sign')][switch]$Bundle
)
$ErrorActionPreference = 'Stop'
$blob = $SigningKey.Key.Export([Security.Cryptography.CngKeyBlobFormat]::EccPublicBlob)
if ($blob.Length -ne 72 -or [BitConverter]::ToString($blob,0,8) -cne '45-43-53-31-20-00-00-00') {
    throw 'Use a dedicated ECDSA P-256 key.'
}
$pin = [Convert]::ToBase64String($blob)
if ($ShowPublicKey) { return $pin }
if ($Version.Revision -lt 0 -or ($Version.ToString().Split('.') | Where-Object { [int]$_ -gt 65535 })) {
    throw 'Supply the exact four-part Windows file version.'
}
$path = (Resolve-Path -LiteralPath $Package).Path
$file = "Sable-v$($Version.ToString(3))-win-x64.zip"
if ([IO.Path]::GetFileName($path) -cne $file) { throw "Expected $file." }
if ([IO.File]::Exists("$path.sig")) { throw 'Package signature already exists.' }
$inputFile = [IO.File]::Open($path, 'Open', 'Read', 'Read')
try {
    if (!$inputFile.Length -or $inputFile.Length -gt 256MB) { throw 'Invalid package length.' }
    $length = $inputFile.Length.ToString([Globalization.CultureInfo]::InvariantCulture)
    $hash = (Get-FileHash -InputStream $inputFile -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($Bundle) {
        $folder = [IO.Path]::GetDirectoryName($path)
        $tag = "v$($Version.ToString(3))"
        $manifest = Join-Path $folder "SHA256SUMS-$tag.txt"
        $helper = Join-Path $folder 'install.ps1'
        if (![IO.File]::ReadAllText($helper).Contains("    `$releasePublicKey = '$pin'")) { throw 'The release key does not match this installer.' }
        $lines = @("$hash  $file")
        foreach ($name in "Sable-$tag-source.zip",'install.ps1') {
            $digest = (Get-FileHash -LiteralPath (Join-Path $folder $name) -Algorithm SHA256).Hash.ToLowerInvariant()
            $lines += "$digest  $name"
        }
        $body = ($lines -join "`n") + "`n"
        if (![string]::Equals([IO.File]::ReadAllText($manifest), $body, [StringComparison]::Ordinal)) { throw 'Checksum manifest mismatch.' }
        if ([IO.File]::Exists("$manifest.sig")) { throw 'Checksum signature already exists.' }
        $message = [Text.Encoding]::ASCII.GetBytes("Sable/checksums/v1`n$Version`n$body")
        $manifestSignature = $SigningKey.SignData($message, [Security.Cryptography.HashAlgorithmName]::SHA256)
        if ($manifestSignature.Length -ne 64 -or !$SigningKey.VerifyData($message, $manifestSignature, [Security.Cryptography.HashAlgorithmName]::SHA256)) {
            throw 'Checksum signer self-check failed.'
        }
    }
    $data = [Text.Encoding]::ASCII.GetBytes("Sable/release/v1`nstable`n$file`n$Version`n$length`n$hash`n")
    $signature = $SigningKey.SignData($data, [Security.Cryptography.HashAlgorithmName]::SHA256)
    if ($signature.Length -ne 64 -or !$SigningKey.VerifyData($data, $signature, [Security.Cryptography.HashAlgorithmName]::SHA256)) {
        throw 'Signer self-check failed.'
    }
    $outputs = [ordered]@{ "$path.sig" = $signature }
    if ($Bundle) { $outputs["$manifest.sig"] = $manifestSignature }
    $created = [Collections.Generic.List[string]]::new()
    try {
        foreach ($destination in $outputs.Keys) {
            $outputFile = [IO.File]::Open($destination, 'CreateNew', 'Write', 'None')
            try {
                $created.Add($destination)
                $outputFile.Write($outputs[$destination], 0, 64)
                $outputFile.Flush($true)
            } finally { $outputFile.Dispose() }
        }
    } catch {
        foreach ($destination in $created) { [IO.File]::Delete($destination) }
        throw
    }
    $scope = if ($Bundle) { 'full bundle' } else { 'Windows package only' }
    Write-Output "Signed $file ($Version) $scope SHA-256 $hash"
} finally { $inputFile.Dispose() }
