function Get-ScrcpySettingsPath {
    param([Parameter(Mandatory = $true)][string]$RuntimeRoot)

    return Join-Path $RuntimeRoot "_support\config\scrcpy-settings.ini"
}

function Get-ScrcpyDefaultSettings {
    return [ordered]@{
        global = [ordered]@{
            pause_on_exit           = "if-error"
            enable_video            = "true"
            enable_audio            = "true"
            always_on_top           = "false"
            fullscreen_on_start     = "false"
            stay_awake              = "false"
            turn_screen_off_start   = "false"
            show_touches            = "false"
            window_borderless       = "false"
            print_fps               = "false"
            disable_screensaver     = "false"
            no_clipboard_autosync   = "false"
            prefer_text             = "false"
            keyboard_mode           = "uhid"
            mouse_mode              = ""
            show_ime_with_hard_keyboard = "true"
            display_ime_policy      = ""
            video_codec             = "h264"
            video_codec_options     = ""
            video_bit_rate          = "8M"
            max_fps                 = "120"
            max_size                = "0"
            video_buffer            = "0"
            audio_codec             = "opus"
            audio_source            = ""
            audio_dup               = "false"
            require_audio           = "false"
            audio_codec_options     = ""
            audio_bit_rate          = "128K"
            audio_buffer            = "50"
            audio_output_buffer     = "5"
            window_width            = "0"
            window_height           = "0"
            window_title            = ""
            shortcut_mod            = ""
            screen_off_timeout      = ""
            record_path             = ""
            record_format           = ""
            force_adb_forward       = "false"
            port_range              = ""
            use_usb_by_default      = "false"
            reconnect_last_device   = "true"
            prefer_connected_device = "true"
        }
        standard = [ordered]@{
            max_fps = "120"
        }
        hidden = [ordered]@{}
        "low-latency" = [ordered]@{
            max_fps             = "120"
            video_codec         = "h264"
            audio_buffer        = "30"
            audio_output_buffer = "10"
            force_adb_forward   = "true"
            port_range          = "27184:27199"
            use_usb_by_default  = "true"
        }
        wifi = [ordered]@{
            reconnect_last_device   = "true"
            prefer_connected_device = "true"
            max_fps                 = "120"
            video_codec             = "h264"
            audio_codec             = "opus"
        }
    }
}

function Ensure-ScrcpySettingsFile {
    param([Parameter(Mandatory = $true)][string]$RuntimeRoot)

    $settingsPath = Get-ScrcpySettingsPath -RuntimeRoot $RuntimeRoot
    $settingsDir = Split-Path -Parent $settingsPath

    if (-not (Test-Path -LiteralPath $settingsDir)) {
        New-Item -ItemType Directory -Path $settingsDir | Out-Null
    }

    if (-not (Test-Path -LiteralPath $settingsPath)) {
        $defaults = Get-ScrcpyDefaultSettings
        $lines = New-Object System.Collections.Generic.List[string]

        foreach ($sectionName in $defaults.Keys) {
            $lines.Add("[$sectionName]")
            foreach ($key in $defaults[$sectionName].Keys) {
                $lines.Add("$key = $($defaults[$sectionName][$key])")
            }
            $lines.Add("")
        }

        [System.IO.File]::WriteAllLines($settingsPath, $lines, [System.Text.UTF8Encoding]::new($true))
    }

    return $settingsPath
}

function ConvertFrom-ScrcpyIni {
    param([Parameter(Mandatory = $true)][string]$Path)

    $sections = [ordered]@{}
    $currentSection = $null

    foreach ($rawLine in (Get-Content -LiteralPath $Path)) {
        $line = $rawLine.Trim()
        if (-not $line) {
            continue
        }

        if ($line.StartsWith(";") -or $line.StartsWith("#")) {
            continue
        }

        if ($line -match '^\[(.+?)\]$') {
            $currentSection = $matches[1].Trim().ToLowerInvariant()
            if (-not $sections.Contains($currentSection)) {
                $sections[$currentSection] = [ordered]@{}
            }
            continue
        }

        if (-not $currentSection) {
            continue
        }

        if ($line -match '^(.*?)=(.*)$') {
            $key = $matches[1].Trim().ToLowerInvariant()
            $value = $matches[2].Trim()
            $sections[$currentSection][$key] = $value
        }
    }

    return $sections
}

function Merge-ScrcpySettingMaps {
    param(
        [Parameter(Mandatory = $true)][System.Collections.IDictionary]$Base,
        [Parameter(Mandatory = $true)][System.Collections.IDictionary]$Override
    )

    $merged = [ordered]@{}
    foreach ($key in $Base.Keys) {
        $merged[$key] = $Base[$key]
    }

    foreach ($key in $Override.Keys) {
        if ($null -ne $Override[$key] -and $Override[$key] -ne "") {
            $merged[$key] = $Override[$key]
        }
    }

    return $merged
}

function Get-ScrcpyProfileMergeOrder {
    param([Parameter(Mandatory = $true)][string]$ProfileName)

    switch ($ProfileName.ToLowerInvariant()) {
        "standard" { return @("standard") }
        "hidden" { return @("standard", "hidden") }
        "low-latency" { return @("low-latency") }
        "wifi" { return @("wifi") }
        default { throw "Unknown scrcpy profile: $ProfileName" }
    }
}

function Get-ScrcpyProfileSettings {
    param(
        [Parameter(Mandatory = $true)][string]$RuntimeRoot,
        [Parameter(Mandatory = $true)][string]$ProfileName
    )

    $settingsPath = Ensure-ScrcpySettingsFile -RuntimeRoot $RuntimeRoot
    $defaults = Get-ScrcpyDefaultSettings
    $ini = ConvertFrom-ScrcpyIni -Path $settingsPath

    $profileKey = $ProfileName.ToLowerInvariant()
    $mergeOrder = Get-ScrcpyProfileMergeOrder -ProfileName $profileKey

    $merged = Merge-ScrcpySettingMaps -Base $defaults.global -Override $(if ($ini.Contains("global")) { $ini["global"] } else { [ordered]@{} })

    foreach ($sectionName in $mergeOrder) {
        $sectionDefaults = if ($defaults.Contains($sectionName)) { $defaults[$sectionName] } else { [ordered]@{} }
        $sectionOverrides = if ($ini.Contains($sectionName)) { $ini[$sectionName] } else { [ordered]@{} }
        $merged = Merge-ScrcpySettingMaps -Base $merged -Override $sectionDefaults
        $merged = Merge-ScrcpySettingMaps -Base $merged -Override $sectionOverrides
    }

    return $merged
}

function Get-ScrcpySettingBool {
    param(
        [Parameter(Mandatory = $true)][System.Collections.IDictionary]$Settings,
        [Parameter(Mandatory = $true)][string]$Name,
        [bool]$Default = $false
    )

    if (-not $Settings.Contains($Name)) {
        return $Default
    }

    $value = [string]$Settings[$Name]
    if (-not $value) {
        return $Default
    }

    switch ($value.Trim().ToLowerInvariant()) {
        "1" { return $true }
        "true" { return $true }
        "yes" { return $true }
        "on" { return $true }
        "0" { return $false }
        "false" { return $false }
        "no" { return $false }
        "off" { return $false }
        default { return $Default }
    }
}

function Get-ScrcpySettingValue {
    param(
        [Parameter(Mandatory = $true)][System.Collections.IDictionary]$Settings,
        [Parameter(Mandatory = $true)][string]$Name
    )

    if (-not $Settings.Contains($Name)) {
        return ""
    }

    $value = [string]$Settings[$Name]
    if (-not $value) {
        return ""
    }

    $trimmed = $value.Trim()
    if (-not $trimmed) {
        return ""
    }

    $allowedValues = switch ($Name) {
        "pause_on_exit" { @("true", "false", "if-error") }
        "keyboard_mode" { @("sdk", "uhid", "aoa", "disabled") }
        "mouse_mode" { @("sdk", "uhid", "aoa", "disabled") }
        "display_ime_policy" { @("local", "fallback", "hide") }
        "video_codec" { @("h264", "h265", "av1") }
        "audio_codec" { @("opus", "aac", "flac", "raw") }
        "audio_source" { @("output", "playback", "mic", "mic-unprocessed", "mic-camcorder", "mic-voice-recognition", "mic-voice-communication", "voice-call", "voice-call-uplink", "voice-call-downlink", "voice-performance") }
        "record_format" { @("mp4", "mkv", "m4a", "mka", "opus", "aac", "flac", "wav") }
        default { @() }
    }

    if ($allowedValues.Count -eq 0) {
        return $trimmed
    }

    $normalized = $trimmed.ToLowerInvariant()
    if ($allowedValues -contains $normalized) {
        return $normalized
    }

    return ""
}

function Test-ScrcpyArgumentPresent {
    param(
        [AllowEmptyCollection()]
        [string[]]$Arguments,
        [AllowEmptyCollection()]
        [string[]]$Options
    )

    foreach ($arg in @($Arguments)) {
        if ([string]::IsNullOrWhiteSpace($arg)) {
            continue
        }

        foreach ($option in @($Options)) {
            if ([string]::IsNullOrWhiteSpace($option)) {
                continue
            }

            if ($arg -eq $option) {
                return $true
            }

            if ($option.StartsWith("--") -and $arg.StartsWith("$option=")) {
                return $true
            }
        }
    }

    return $false
}

function Get-ScrcpyArgumentValue {
    param(
        [AllowEmptyCollection()]
        [string[]]$Arguments,
        [AllowEmptyCollection()]
        [string[]]$Options
    )

    $argsList = @($Arguments)
    for ($i = 0; $i -lt $argsList.Count; $i++) {
        $arg = $argsList[$i]
        if ([string]::IsNullOrWhiteSpace($arg)) {
            continue
        }

        foreach ($option in @($Options)) {
            if ([string]::IsNullOrWhiteSpace($option)) {
                continue
            }

            if ($arg -eq $option) {
                if ($i + 1 -lt $argsList.Count) {
                    return [string]$argsList[$i + 1]
                }
            }

            if ($option.StartsWith("--") -and $arg.StartsWith("$option=")) {
                return $arg.Substring($option.Length + 1)
            }
        }
    }

    return $null
}

function Get-ScrcpyEffectiveKeyboardMode {
    param(
        [Parameter(Mandatory = $true)][System.Collections.IDictionary]$Settings,
        [AllowEmptyCollection()]
        [string[]]$UserArguments
    )

    $userKeyboardMode = Get-ScrcpyArgumentValue -Arguments $UserArguments -Options @("--keyboard")
    if (-not [string]::IsNullOrWhiteSpace($userKeyboardMode)) {
        return $userKeyboardMode.Trim().ToLowerInvariant()
    }

    if (Test-ScrcpyArgumentPresent -Arguments $UserArguments -Options @("-K")) {
        return "uhid"
    }

    if ($Settings.Contains("keyboard_mode") -and -not [string]::IsNullOrWhiteSpace([string]$Settings["keyboard_mode"])) {
        return (Get-ScrcpySettingValue -Settings $Settings -Name "keyboard_mode")
    }

    return ""
}

function Add-ScrcpyMappedArgument {
    param(
        [AllowEmptyCollection()]
        [Parameter(Mandatory = $true)][System.Collections.Generic.List[string]]$Arguments,
        [Parameter(Mandatory = $true)][System.Collections.IDictionary]$Settings,
        [Parameter(Mandatory = $true)][string]$Name,
        [Parameter(Mandatory = $true)][string]$Flag,
        [AllowEmptyCollection()]
        [string[]]$UserArguments,
        [AllowEmptyCollection()]
        [string[]]$MatchOptions,
        [switch]$SkipZero
    )

    $optionsToCheck = if ($MatchOptions -and $MatchOptions.Count -gt 0) { $MatchOptions } else { @($Flag) }
    if (Test-ScrcpyArgumentPresent -Arguments $UserArguments -Options $optionsToCheck) {
        return
    }

    if (-not $Settings.Contains($Name)) {
        return
    }

    $value = Get-ScrcpySettingValue -Settings $Settings -Name $Name
    if (-not $value) {
        return
    }

    if ($SkipZero -and $value -eq "0") {
        return
    }

    $Arguments.Add("$Flag=$value")
}

function Add-ScrcpySwitchArgument {
    param(
        [AllowEmptyCollection()]
        [Parameter(Mandatory = $true)][System.Collections.Generic.List[string]]$Arguments,
        [Parameter(Mandatory = $true)][System.Collections.IDictionary]$Settings,
        [Parameter(Mandatory = $true)][string]$Name,
        [Parameter(Mandatory = $true)][string]$Flag,
        [AllowEmptyCollection()]
        [string[]]$UserArguments,
        [AllowEmptyCollection()]
        [string[]]$MatchOptions
    )

    $optionsToCheck = if ($MatchOptions -and $MatchOptions.Count -gt 0) { $MatchOptions } else { @($Flag) }
    if (Test-ScrcpyArgumentPresent -Arguments $UserArguments -Options $optionsToCheck) {
        return
    }

    if (Get-ScrcpySettingBool -Settings $Settings -Name $Name) {
        $Arguments.Add($Flag)
    }
}

function Convert-ScrcpySettingsToArgs {
    param(
        [Parameter(Mandatory = $true)][System.Collections.IDictionary]$Settings,
        [AllowEmptyCollection()]
        [string[]]$UserArguments
    )

    $arguments = New-Object System.Collections.Generic.List[string]
    $userArgs = @($UserArguments | Where-Object { $null -ne $_ -and $_ -ne "" })

    $pauseOnExitValue = Get-ScrcpySettingValue -Settings $Settings -Name "pause_on_exit"
    if (
        $pauseOnExitValue -and
        -not (Test-ScrcpyArgumentPresent -Arguments $userArgs -Options @("--pause-on-exit"))
    ) {
        $arguments.Add("--pause-on-exit=$pauseOnExitValue")
    }

    Add-ScrcpySwitchArgument -Arguments $arguments -Settings $Settings -Name "always_on_top" -Flag "--always-on-top" -UserArguments $userArgs
    Add-ScrcpySwitchArgument -Arguments $arguments -Settings $Settings -Name "fullscreen_on_start" -Flag "-f" -UserArguments $userArgs -MatchOptions @("-f", "--fullscreen")
    Add-ScrcpySwitchArgument -Arguments $arguments -Settings $Settings -Name "stay_awake" -Flag "-w" -UserArguments $userArgs -MatchOptions @("-w", "--stay-awake")
    Add-ScrcpySwitchArgument -Arguments $arguments -Settings $Settings -Name "turn_screen_off_start" -Flag "-S" -UserArguments $userArgs -MatchOptions @("-S", "--turn-screen-off")
    Add-ScrcpySwitchArgument -Arguments $arguments -Settings $Settings -Name "show_touches" -Flag "-t" -UserArguments $userArgs -MatchOptions @("-t", "--show-touches")
    Add-ScrcpySwitchArgument -Arguments $arguments -Settings $Settings -Name "window_borderless" -Flag "--window-borderless" -UserArguments $userArgs
    Add-ScrcpySwitchArgument -Arguments $arguments -Settings $Settings -Name "print_fps" -Flag "--print-fps" -UserArguments $userArgs
    Add-ScrcpySwitchArgument -Arguments $arguments -Settings $Settings -Name "disable_screensaver" -Flag "--disable-screensaver" -UserArguments $userArgs
    Add-ScrcpySwitchArgument -Arguments $arguments -Settings $Settings -Name "no_clipboard_autosync" -Flag "--no-clipboard-autosync" -UserArguments $userArgs
    $effectiveKeyboardMode = Get-ScrcpyEffectiveKeyboardMode -Settings $Settings -UserArguments $userArgs
    $sdkCompatibleKeyboardMode = [string]::IsNullOrWhiteSpace($effectiveKeyboardMode) -or $effectiveKeyboardMode -eq "sdk"
    if ($sdkCompatibleKeyboardMode) {
        Add-ScrcpySwitchArgument -Arguments $arguments -Settings $Settings -Name "prefer_text" -Flag "--prefer-text" -UserArguments $userArgs -MatchOptions @("--prefer-text", "--raw-key-events")
    }

    Add-ScrcpySwitchArgument -Arguments $arguments -Settings $Settings -Name "force_adb_forward" -Flag "--force-adb-forward" -UserArguments $userArgs

    Add-ScrcpyMappedArgument -Arguments $arguments -Settings $Settings -Name "keyboard_mode" -Flag "--keyboard" -UserArguments $userArgs -MatchOptions @("--keyboard", "-K")
    Add-ScrcpyMappedArgument -Arguments $arguments -Settings $Settings -Name "mouse_mode" -Flag "--mouse" -UserArguments $userArgs
    Add-ScrcpyMappedArgument -Arguments $arguments -Settings $Settings -Name "display_ime_policy" -Flag "--display-ime-policy" -UserArguments $userArgs

    $videoOptions = @("--no-video", "--video-codec", "--video-codec-options", "-b", "--video-bit-rate", "--max-fps", "-m", "--max-size", "--video-buffer")
    $audioOptions = @("--no-audio", "--audio-codec", "--audio-source", "--audio-codec-options", "--audio-bit-rate", "--audio-buffer", "--audio-output-buffer", "--audio-dup", "--require-audio")

    $disableVideoExplicit = Test-ScrcpyArgumentPresent -Arguments $userArgs -Options @("--no-video")
    $disableAudioExplicit = Test-ScrcpyArgumentPresent -Arguments $userArgs -Options @("--no-audio")
    $videoArgsSpecified = Test-ScrcpyArgumentPresent -Arguments $userArgs -Options $videoOptions
    $audioArgsSpecified = Test-ScrcpyArgumentPresent -Arguments $userArgs -Options $audioOptions

    if (-not $disableVideoExplicit) {
        if (-not $videoArgsSpecified -and -not (Get-ScrcpySettingBool -Settings $Settings -Name "enable_video" -Default $true)) {
            $arguments.Add("--no-video")
        } else {
            Add-ScrcpyMappedArgument -Arguments $arguments -Settings $Settings -Name "video_codec" -Flag "--video-codec" -UserArguments $userArgs
            Add-ScrcpyMappedArgument -Arguments $arguments -Settings $Settings -Name "video_codec_options" -Flag "--video-codec-options" -UserArguments $userArgs
            Add-ScrcpyMappedArgument -Arguments $arguments -Settings $Settings -Name "video_bit_rate" -Flag "--video-bit-rate" -UserArguments $userArgs -MatchOptions @("-b", "--video-bit-rate")
            Add-ScrcpyMappedArgument -Arguments $arguments -Settings $Settings -Name "max_fps" -Flag "--max-fps" -UserArguments $userArgs -SkipZero
            Add-ScrcpyMappedArgument -Arguments $arguments -Settings $Settings -Name "max_size" -Flag "--max-size" -UserArguments $userArgs -MatchOptions @("-m", "--max-size") -SkipZero
            Add-ScrcpyMappedArgument -Arguments $arguments -Settings $Settings -Name "video_buffer" -Flag "--video-buffer" -UserArguments $userArgs -SkipZero
        }
    }

    if (-not $disableAudioExplicit) {
        if (-not $audioArgsSpecified -and -not (Get-ScrcpySettingBool -Settings $Settings -Name "enable_audio" -Default $true)) {
            $arguments.Add("--no-audio")
        } else {
            Add-ScrcpyMappedArgument -Arguments $arguments -Settings $Settings -Name "audio_codec" -Flag "--audio-codec" -UserArguments $userArgs
            Add-ScrcpyMappedArgument -Arguments $arguments -Settings $Settings -Name "audio_source" -Flag "--audio-source" -UserArguments $userArgs
            Add-ScrcpyMappedArgument -Arguments $arguments -Settings $Settings -Name "audio_codec_options" -Flag "--audio-codec-options" -UserArguments $userArgs
            Add-ScrcpyMappedArgument -Arguments $arguments -Settings $Settings -Name "audio_bit_rate" -Flag "--audio-bit-rate" -UserArguments $userArgs
            Add-ScrcpyMappedArgument -Arguments $arguments -Settings $Settings -Name "audio_buffer" -Flag "--audio-buffer" -UserArguments $userArgs
            Add-ScrcpyMappedArgument -Arguments $arguments -Settings $Settings -Name "audio_output_buffer" -Flag "--audio-output-buffer" -UserArguments $userArgs
            Add-ScrcpySwitchArgument -Arguments $arguments -Settings $Settings -Name "audio_dup" -Flag "--audio-dup" -UserArguments $userArgs
            Add-ScrcpySwitchArgument -Arguments $arguments -Settings $Settings -Name "require_audio" -Flag "--require-audio" -UserArguments $userArgs
        }
    }

    Add-ScrcpyMappedArgument -Arguments $arguments -Settings $Settings -Name "window_width" -Flag "--window-width" -UserArguments $userArgs -SkipZero
    Add-ScrcpyMappedArgument -Arguments $arguments -Settings $Settings -Name "window_height" -Flag "--window-height" -UserArguments $userArgs -SkipZero
    Add-ScrcpyMappedArgument -Arguments $arguments -Settings $Settings -Name "screen_off_timeout" -Flag "--screen-off-timeout" -UserArguments $userArgs
    Add-ScrcpyMappedArgument -Arguments $arguments -Settings $Settings -Name "record_path" -Flag "--record" -UserArguments $userArgs -MatchOptions @("-r", "--record")
    Add-ScrcpyMappedArgument -Arguments $arguments -Settings $Settings -Name "record_format" -Flag "--record-format" -UserArguments $userArgs
    Add-ScrcpyMappedArgument -Arguments $arguments -Settings $Settings -Name "window_title" -Flag "--window-title" -UserArguments $userArgs
    Add-ScrcpyMappedArgument -Arguments $arguments -Settings $Settings -Name "shortcut_mod" -Flag "--shortcut-mod" -UserArguments $userArgs
    Add-ScrcpyMappedArgument -Arguments $arguments -Settings $Settings -Name "port_range" -Flag "--port" -UserArguments $userArgs -MatchOptions @("-p", "--port")

    return @($arguments)
}
