<#
.SYNOPSIS
  Package family name (Name_PublisherId) for an MSIX identity, as winget's PackageFamilyName needs it.
  PublisherId: SHA-256 of the UTF-16LE publisher, first 8 bytes, written as 13 base-32 characters.
.EXAMPLE
  .\packaging\package-family-name.ps1 -Name SvaraSaar.Intelligence -Publisher "CN=SvaraSaar Dev"
#>
param(
    [Parameter(Mandatory)] [string] $Name,
    [Parameter(Mandatory)] [string] $Publisher
)

$hash = [Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::Unicode.GetBytes($Publisher))
$bits = -join ($hash[0..7] | ForEach-Object { [Convert]::ToString($_, 2).PadLeft(8, '0') })
$bits += '0'   # 64 bits + 1 padding bit = 13 groups of 5
$alphabet = '0123456789abcdefghjkmnpqrstvwxyz'
$id = -join (0..12 | ForEach-Object { $alphabet[[Convert]::ToInt32($bits.Substring($_ * 5, 5), 2)] })
"$($Name)_$id"
