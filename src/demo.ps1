$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Speech
$synth = New-Object System.Speech.Synthesis.SpeechSynthesizer
try {
    $voices = @($synth.GetInstalledVoices() | Where-Object { $_.Enabled -and $_.VoiceInfo.Culture.TwoLetterISOLanguageName -eq 'en' })
    if ($voices.Count -eq 0) { throw 'Install an English Windows speech voice to create the demo.' }
    $synth.SelectVoice($voices[0].VoiceInfo.Name)
    $format = [System.Speech.AudioFormat.SpeechAudioFormatInfo]::new(16000,[System.Speech.AudioFormat.AudioBitsPerSample]::Sixteen,[System.Speech.AudioFormat.AudioChannel]::Mono)
    $synth.SetOutputToWaveFile((Join-Path $PWD 'demo.wav'),$format)
    $synth.Speak("Thank you for joining today's meeting. Before we deploy the new model, we need to reduce the response time by twenty percent without losing accuracy. The team will review the results on Friday. Does anyone have any questions?")
} finally { $synth.Dispose() }
