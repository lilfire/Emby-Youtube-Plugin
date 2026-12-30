param([Parameter(Mandatory=$true)][string]$Directory)
$ErrorActionPreference = 'Stop'
$root = Get-Item -LiteralPath $Directory
if (!$root.PSIsContainer -or !$root.Parent) { throw 'A dedicated backup directory is required.' }
$owner = [Security.Principal.WindowsIdentity]::GetCurrent().User
function Protect([System.IO.FileSystemInfo]$item) {
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked backup path.' }
    $acl = $item.GetAccessControl([Security.AccessControl.AccessControlSections]::Access)
    $acl.SetAccessRuleProtection($true, $false)
    foreach ($rule in $acl.Access) { $acl.RemoveAccessRuleAll($rule) }
    $inheritance = if ($item.PSIsContainer) { 'ContainerInherit,ObjectInherit' } else { 'None' }
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
        $owner, 'FullControl', $inheritance, 'None', 'Allow'))
    $item.SetAccessControl($acl)
    $actual = $item.GetAccessControl([Security.AccessControl.AccessControlSections]::Access)
    $rules = $actual.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])
    if (!$actual.AreAccessRulesProtected -or $rules.Count -ne 1 -or !$rules[0].IdentityReference.Equals($owner)) {
        throw 'Backup permissions could not be verified.'
    }
    if ($item.PSIsContainer) {
        foreach ($child in Get-ChildItem -LiteralPath $item.FullName -Force) { Protect $child }
    }
}
Protect $root
