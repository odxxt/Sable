# Use an offline CNG signer. This script never exports private key material.
[CmdletBinding(DefaultParameterSetName='Sign')]
param(
    [Parameter(Mandatory)][Security.Cryptography.ECDsaCng]$SigningKey,
    [Parameter(Mandatory,ParameterSetName='Pin')][switch]$ShowPublicKey,
    [Parameter(Mandatory,ParameterSetName='Sign')][string]$Package,
    [Parameter(Mandatory,ParameterSetName='Sign')][version]$Version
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
$inputFile = [IO.File]::Open($path, 'Open', 'Read', 'Read')
try {
    if (!$inputFile.Length -or $inputFile.Length -gt 256MB) { throw 'Invalid package length.' }
    $length = $inputFile.Length.ToString([Globalization.CultureInfo]::InvariantCulture)
    $hash = (Get-FileHash -InputStream $inputFile -Algorithm SHA256).Hash.ToLowerInvariant()
    $data = [Text.Encoding]::ASCII.GetBytes("Sable/release/v1`nstable`n$file`n$Version`n$length`n$hash`n")
    $signature = $SigningKey.SignData($data, [Security.Cryptography.HashAlgorithmName]::SHA256)
    if ($signature.Length -ne 64 -or !$SigningKey.VerifyData($data, $signature, [Security.Cryptography.HashAlgorithmName]::SHA256)) {
        throw 'Signer self-check failed.'
    }
    $outputFile = [IO.File]::Open("$path.sig", 'CreateNew', 'Write', 'None')
    try { $outputFile.Write($signature, 0, $signature.Length) } finally { $outputFile.Dispose() }
    Write-Output "Signed $file ($Version) SHA-256 $hash"
} finally { $inputFile.Dispose() }
