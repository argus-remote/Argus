$ErrorActionPreference = 'Stop'

# The checksum must be filled with the SHA-256 of the published release asset.
$toolsDir = Split-Path -Parent $MyInvocation.MyCommand.Definition
$packageArgs = @{
    packageName   = 'argus-remote'
    fileType      = 'zip'
    url           = 'https://github.com/evannn212012-tech/Argus/releases/download/v2.0.0/Argus.Server-2.0.0.zip'
    checksum      = 'REMPLACER-PAR-LE-SHA256'
    checksumType  = 'sha256'
    destination   = $toolsDir
    unzipLocation = $toolsDir
}

Install-ChocolateyZipPackage @packageArgs
