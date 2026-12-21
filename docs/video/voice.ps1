# Reads docs\video\script.json aloud with a Windows voice: one WAV per sentence in <folder>\voice
param([string]$Folder, [string]$Voice = 'Microsoft Mark', [double]$Rate = 0.95)
$ErrorActionPreference = 'Stop'; Add-Type -AssemblyName System.Runtime.WindowsRuntime
$null = [Windows.Media.SpeechSynthesis.SpeechSynthesizer, Windows.Media.SpeechSynthesis, ContentType = WindowsRuntime]; $null = [Windows.Storage.Streams.DataReader, Windows.Storage.Streams, ContentType = WindowsRuntime]
$asTask = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' } | Select-Object -First 1
function Wait-Result($operation, [type]$type) { $task = $asTask.MakeGenericMethod($type).Invoke($null, @($operation)); $task.Wait(); $task.Result }
$speaker = New-Object Windows.Media.SpeechSynthesis.SpeechSynthesizer; $speaker.Voice = [Windows.Media.SpeechSynthesis.SpeechSynthesizer]::AllVoices | Where-Object DisplayName -eq $Voice | Select-Object -First 1; $speaker.Options.SpeakingRate = $Rate
New-Item -ItemType Directory -Force "$Folder\voice" | Out-Null; $scenes = Get-Content "$PSScriptRoot\script.json" -Raw -Encoding UTF8 | ConvertFrom-Json
foreach ($scene in $scenes) {
    $i = 0
    foreach ($text in $scene[1]) {
        $stream = Wait-Result ($speaker.SynthesizeTextToStreamAsync($text)) ([Windows.Media.SpeechSynthesis.SpeechSynthesisStream])
        $reader = New-Object Windows.Storage.Streams.DataReader($stream.GetInputStreamAt(0)); $null = Wait-Result ($reader.LoadAsync([uint32]$stream.Size)) ([uint32])
        $bytes = New-Object byte[] $stream.Size; $reader.ReadBytes($bytes); [IO.File]::WriteAllBytes("$Folder\voice\$($scene[0])-$i.wav", $bytes); $i++
    }
}
