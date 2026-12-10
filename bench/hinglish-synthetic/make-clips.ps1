# Regenerates the synthetic WAV clips from clips.json with the Windows desktop voices.
# Output: <id>.wav, 16 kHz mono 16-bit, next to this script.
#   powershell -ExecutionPolicy Bypass -File bench\hinglish-synthetic\make-clips.ps1
$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Speech
$here = $PSScriptRoot
$manifest = Get-Content (Join-Path $here "clips.json") -Raw -Encoding UTF8 | ConvertFrom-Json
$format = New-Object System.Speech.AudioFormat.SpeechAudioFormatInfo(16000,
    [System.Speech.AudioFormat.AudioBitsPerSample]::Sixteen, [System.Speech.AudioFormat.AudioChannel]::Mono)
foreach ($clip in $manifest.clips) {
    $synth = New-Object System.Speech.Synthesis.SpeechSynthesizer
    $synth.SelectVoice($clip.voice)
    $synth.Rate = [int]$clip.rate
    $out = Join-Path $here ($clip.id + ".wav")
    $synth.SetOutputToWaveFile($out, $format)
    $synth.Speak($clip.roman)
    $synth.Dispose()
    Write-Host ("{0}  {1}" -f $clip.id, $clip.roman)
}
