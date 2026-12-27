# Inventory only. Print a shareable JSON draft for one VID:PID, never device paths.
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^[0-9A-Fa-f]{4}:[0-9A-Fa-f]{4}$')]
    [string] $UsbId
)

$ErrorActionPreference = 'Stop'
$vid, $pidHex = $UsbId.ToUpperInvariant().Split(':')
$prefix = "VID_$vid&PID_$pidHex"
$interfaces = foreach ($device in Get-PnpDevice -PresentOnly) {
    if ($device.InstanceId -notmatch "^(USB|HID)\\$prefix(?=&|\\)") { continue }
    $bus = $Matches[1].ToUpperInvariant()
    $hardware = $device.InstanceId.Split('\')[1]
    $mi = $null
    $collection = $null
    if ($hardware -match '&MI_([0-9a-f]{2})(?=&|$)') { $mi = $Matches[1].ToUpperInvariant() }
    if ($hardware -match '&COL([0-9a-f]{2})(?=&|$)') { $collection = $Matches[1].ToUpperInvariant() }
    $type = if ($device.Class -eq 'Ports') { 'COM' } else { $bus }
    [ordered]@{ transport = $type; interface = $mi; collection = $collection }
}
if (!$interfaces) { throw 'No present USB or HID interface matches this VID:PID.' }
[ordered]@{
    usbId = $UsbId.ToUpperInvariant()
    interfaces = @($interfaces)
    manufacturer = ''
    model = ''
    firmware = ''
    resolution = ''
    shape = ''
    rotation = ''
    protocolReference = ''
    measuredVisibleFps = $null
} | ConvertTo-Json -Depth 4
