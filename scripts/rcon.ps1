# Sends a console command to the running practice server over Source RCON.
# Example: .\scripts\rcon.ps1 css_plugins list
[CmdletBinding(PositionalBinding = $false)]
param(
    [Parameter(Mandatory, Position = 0, ValueFromRemainingArguments)][string[]]$Command,
    [string]$Server = '127.0.0.1',
    [int]$Port = 27015,
    [string]$Password = 'instasmoke'
)
$ErrorActionPreference = 'Stop'

function Send-Packet($stream, [int]$id, [int]$type, [string]$body) {
    $bytes = [Text.Encoding]::UTF8.GetBytes($body)
    $packet = New-Object byte[] (14 + $bytes.Length)
    [BitConverter]::GetBytes(10 + $bytes.Length).CopyTo($packet, 0)
    [BitConverter]::GetBytes($id).CopyTo($packet, 4)
    [BitConverter]::GetBytes($type).CopyTo($packet, 8)
    $bytes.CopyTo($packet, 12)
    $stream.Write($packet, 0, $packet.Length)
}

function Read-Exactly($stream, [int]$count) {
    $buf = New-Object byte[] $count
    $read = 0
    while ($read -lt $count) {
        $n = $stream.Read($buf, $read, $count - $read)
        if ($n -le 0) { throw "Connection closed" }
        $read += $n
    }
    $buf
}

function Read-Packet($stream) {
    $size = [BitConverter]::ToInt32((Read-Exactly $stream 4), 0)
    $data = Read-Exactly $stream $size
    [pscustomobject]@{
        Id   = [BitConverter]::ToInt32($data, 0)
        Type = [BitConverter]::ToInt32($data, 4)
        Body = [Text.Encoding]::UTF8.GetString($data, 8, $size - 10)
    }
}

$client = New-Object Net.Sockets.TcpClient($Server, $Port)
$stream = $client.GetStream()
$stream.ReadTimeout = 3000
try {
    Send-Packet $stream 1 3 $Password
    do { $auth = Read-Packet $stream } while ($auth.Type -ne 2)
    if ($auth.Id -eq -1) { throw "RCON password rejected" }

    Send-Packet $stream 2 2 ($Command -join ' ')
    try {
        while ($true) { (Read-Packet $stream).Body }
    } catch [IO.IOException] { }  # read timeout = no more output
} finally {
    $client.Close()
}
