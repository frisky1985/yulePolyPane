param(
    [Parameter(Mandatory = $true)][string]$AppPath,
    [Parameter(Mandatory = $true)][string]$OutputDirectory
)

$ErrorActionPreference = "Stop"
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$script:Results = [ordered]@{}
$script:Window = $null
$script:Process = $null

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms

Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class PolyPaneWin32 {
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr hWnd, int x, int y, int width, int height, bool repaint);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint dx, uint dy, int data, UIntPtr extraInfo);
    [DllImport("user32.dll")] public static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extraInfo);
}
"@

function Write-Log([string]$Message) {
    $line = "$(Get-Date -Format o) $Message"
    Write-Host $line
    Add-Content -Path (Join-Path $OutputDirectory "validation.log") -Value $line
}

function Find-Named {
    param(
        [System.Windows.Automation.AutomationElement]$Root,
        [string]$Name,
        [bool]$ButtonOnly = $false
    )
    $nameCondition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::NameProperty,
        $Name)
    if ($ButtonOnly) {
        $buttonCondition = [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::Button)
        $condition = [System.Windows.Automation.AndCondition]::new($nameCondition, $buttonCondition)
    }
    else {
        $condition = $nameCondition
    }
    return $Root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}

function Wait-Named {
    param(
        [System.Windows.Automation.AutomationElement]$Root,
        [string]$Name,
        [bool]$ButtonOnly = $false,
        [int]$TimeoutSeconds = 20
    )
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    do {
        $element = Find-Named -Root $Root -Name $Name -ButtonOnly $ButtonOnly
        if ($null -ne $element) {
            return $element
        }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "UI element not found within $TimeoutSeconds seconds: $Name (button=$ButtonOnly)"
}

function Wait-TextContaining {
    param(
        [System.Windows.Automation.AutomationElement]$Root,
        [string]$Needle,
        [int]$TimeoutSeconds = 20
    )
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    do {
        $elements = $Root.FindAll(
            [System.Windows.Automation.TreeScope]::Descendants,
            [System.Windows.Automation.Condition]::TrueCondition)
        foreach ($element in $elements) {
            if ($element.Current.Name.Contains($Needle)) {
                return $element
            }
        }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Text not found within $TimeoutSeconds seconds: $Needle"
}

function Invoke-Button {
    param(
        [System.Windows.Automation.AutomationElement]$Root,
        [string]$Name,
        [int]$TimeoutSeconds = 20
    )
    $element = Wait-Named -Root $Root -Name $Name -ButtonOnly $true -TimeoutSeconds $TimeoutSeconds
    $pattern = $element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
    if ($pattern -isnot [System.Windows.Automation.InvokePattern]) {
        throw "Button does not expose InvokePattern: $Name"
    }
    $pattern.Invoke()
    Write-Log "Clicked $Name"
    Start-Sleep -Milliseconds 250
}

function Invoke-ZoomOut {
    param([System.Windows.Automation.AutomationElement]$Root)
    $plus = Wait-Named -Root $Root -Name "+" -ButtonOnly $true
    $plusRect = $plus.Current.BoundingRectangle
    $buttonCondition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Button)
    $buttons = $Root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $buttonCondition)
    $candidate = $null
    foreach ($button in $buttons) {
        $rect = $button.Current.BoundingRectangle
        if ([Math]::Abs($rect.Top - $plusRect.Top) -lt 4 -and
            $rect.Right -lt $plusRect.Left -and
            ($null -eq $candidate -or $rect.Right -gt $candidate.Current.BoundingRectangle.Right)) {
            $candidate = $button
        }
    }
    if ($null -eq $candidate) {
        throw "Could not locate the zoom out button to the left of +"
    }
    $pattern = $candidate.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
    $pattern.Invoke()
    Write-Log "Clicked zoom out (UIA name=$($candidate.Current.Name))"
    Start-Sleep -Milliseconds 250
}

function Wait-Window {
    param([System.Diagnostics.Process]$Process)
    $deadline = [DateTime]::UtcNow.AddSeconds(45)
    do {
        if ($Process.HasExited) {
            throw "PolyPane exited during startup with code $($Process.ExitCode)"
        }
        $windows = [System.Windows.Automation.AutomationElement]::RootElement.FindAll(
            [System.Windows.Automation.TreeScope]::Children,
            [System.Windows.Automation.Condition]::TrueCondition)
        foreach ($candidate in $windows) {
            if ($candidate.Current.ControlType -eq [System.Windows.Automation.ControlType]::Window -and
                $candidate.Current.Name -eq "PolyPane") {
                return $candidate
            }
        }
        Start-Sleep -Milliseconds 300
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "PolyPane main window was not exposed through Windows UI Automation"
}

function Write-UiTree {
    param([System.Windows.Automation.AutomationElement]$Root)
    $path = Join-Path $OutputDirectory "uia-tree.txt"
    $elements = $Root.FindAll(
        [System.Windows.Automation.TreeScope]::Descendants,
        [System.Windows.Automation.Condition]::TrueCondition)
    $lines = [System.Collections.Generic.List[string]]::new()
    $index = 0
    foreach ($element in $elements) {
        if ($index -ge 700) {
            break
        }
        $lines.Add("$($element.Current.ControlType.ProgrammaticName) | $($element.Current.Name)")
        $index++
    }
    Set-Content -Path $path -Value $lines
}

function Save-WindowScreenshot {
    param(
        [System.Windows.Automation.AutomationElement]$Root,
        [string]$Name
    )
    [PolyPaneWin32]::SetForegroundWindow([IntPtr]$Root.Current.NativeWindowHandle) | Out-Null
    Start-Sleep -Milliseconds 250
    $rect = $Root.Current.BoundingRectangle
    $width = [Math]::Max(1, [int]$rect.Width)
    $height = [Math]::Max(1, [int]$rect.Height)
    $bitmap = [System.Drawing.Bitmap]::new($width, $height)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.CopyFromScreen([int]$rect.Left, [int]$rect.Top, 0, 0, $bitmap.Size)
        $path = Join-Path $OutputDirectory $Name
        $bitmap.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
        Write-Log "Saved $Name ($width x $height)"
    }
    finally {
        $graphics.Dispose()
        $bitmap.Dispose()
    }
}

function Invoke-CtrlWheel {
    param(
        [System.Windows.Automation.AutomationElement]$Root,
        [int]$Delta
    )
    $plus = Wait-Named -Root $Root -Name "+" -ButtonOnly $true
    $rect = $plus.Current.BoundingRectangle
    $x = [int]$rect.Left + 30
    $y = [int]$rect.Bottom + 130
    [PolyPaneWin32]::SetForegroundWindow([IntPtr]$Root.Current.NativeWindowHandle) | Out-Null
    [PolyPaneWin32]::SetCursorPos($x, $y) | Out-Null
    Start-Sleep -Milliseconds 150
    [PolyPaneWin32]::keybd_event(0x11, 0, 0, [UIntPtr]::Zero)
    try {
        [PolyPaneWin32]::mouse_event(0x0800, 0, 0, $Delta, [UIntPtr]::Zero)
    }
    finally {
        [PolyPaneWin32]::keybd_event(0x11, 0, 0x0002, [UIntPtr]::Zero)
    }
    Start-Sleep -Milliseconds 300
    Write-Log "Sent Ctrl+wheel $Delta at $x,$y"
}

try {
    if (-not (Test-Path $AppPath)) {
        throw "Application not found: $AppPath"
    }
    $startupRoot = Join-Path $env:RUNNER_TEMP "polypane-ui-startup"
    New-Item -ItemType Directory -Force -Path $startupRoot | Out-Null
    Write-Log "Starting $AppPath with startup root $startupRoot"
    $script:Process = Start-Process -FilePath $AppPath -ArgumentList "`"$startupRoot`"" -PassThru
    $script:Window = Wait-Window -Process $script:Process
    [PolyPaneWin32]::MoveWindow(
        [IntPtr]$script:Window.Current.NativeWindowHandle,
        0, 0, 1280, 720, $true) | Out-Null
    [PolyPaneWin32]::SetForegroundWindow([IntPtr]$script:Window.Current.NativeWindowHandle) | Out-Null
    Start-Sleep -Seconds 1
    Write-Log "Windows UI Automation connected; screen=$([System.Windows.Forms.Screen]::PrimaryScreen.Bounds.Width)x$([System.Windows.Forms.Screen]::PrimaryScreen.Bounds.Height)"

    Invoke-Button -Root $script:Window -Name "Trace"
    Invoke-Button -Root $script:Window -Name "Create demo"
    Wait-Named -Root $script:Window -Name "Fold" -ButtonOnly $true -TimeoutSeconds 45 | Out-Null
    Wait-Named -Root $script:Window -Name "100%" | Out-Null
    $script:Results.default100 = $true
    Save-WindowScreenshot -Root $script:Window -Name "01-windows-default-100.png"

    Invoke-Button -Root $script:Window -Name "+"
    Wait-Named -Root $script:Window -Name "110%" | Out-Null
    $script:Results.zoomIn110 = $true
    Save-WindowScreenshot -Root $script:Window -Name "02-windows-zoom-in-110.png"

    Invoke-Button -Root $script:Window -Name "Reset"
    Wait-Named -Root $script:Window -Name "100%" | Out-Null
    $script:Results.reset100 = $true

    for ($index = 0; $index -lt 6; $index++) {
        Invoke-ZoomOut -Root $script:Window
    }
    Wait-Named -Root $script:Window -Name "50%" | Out-Null
    Invoke-ZoomOut -Root $script:Window
    Wait-Named -Root $script:Window -Name "50%" | Out-Null
    $script:Results.zoomOutAndClamp50 = $true
    Save-WindowScreenshot -Root $script:Window -Name "03-windows-zoom-out-50.png"

    Invoke-Button -Root $script:Window -Name "Fold"
    Wait-Named -Root $script:Window -Name "Unfold" -ButtonOnly $true | Out-Null
    Wait-TextContaining -Root $script:Window -Needle "11 stations" | Out-Null
    $script:Results.foldSummary = $true
    Save-WindowScreenshot -Root $script:Window -Name "04-windows-folded-50.png"

    Invoke-Button -Root $script:Window -Name "Unfold"
    Wait-Named -Root $script:Window -Name "50%" | Out-Null
    $script:Results.unfoldPreserves50 = $true
    Save-WindowScreenshot -Root $script:Window -Name "05-windows-unfolded-50.png"

    Invoke-Button -Root $script:Window -Name "Reset"
    Wait-Named -Root $script:Window -Name "100%" | Out-Null
    Invoke-CtrlWheel -Root $script:Window -Delta 120
    Wait-Named -Root $script:Window -Name "110%" | Out-Null
    $script:Results.ctrlWheel110 = $true
    Save-WindowScreenshot -Root $script:Window -Name "06-windows-ctrl-wheel-110.png"

    for ($index = 0; $index -lt 10; $index++) {
        Invoke-CtrlWheel -Root $script:Window -Delta 120
    }
    Wait-Named -Root $script:Window -Name "200%" | Out-Null
    $script:Results.ctrlWheelClamp200 = $true
    Save-WindowScreenshot -Root $script:Window -Name "07-windows-ctrl-wheel-200.png"

    Invoke-Button -Root $script:Window -Name "Reset"
    Wait-Named -Root $script:Window -Name "100%" | Out-Null
    $script:Results.finalReset100 = $true
    Save-WindowScreenshot -Root $script:Window -Name "08-windows-final-100.png"
    Write-UiTree -Root $script:Window
    $script:Results | ConvertTo-Json | Set-Content -Path (Join-Path $OutputDirectory "results.json")
    Write-Log "WINDOWS V-MODEL VALIDATION PASSED"
}
catch {
    Write-Log "VALIDATION FAILED: $($_.Exception.ToString())"
    try {
        if ($null -ne $script:Window) {
            Save-WindowScreenshot -Root $script:Window -Name "99-windows-failure.png"
            Write-UiTree -Root $script:Window
        }
    }
    catch {
        Write-Log "Failed to capture failure evidence: $($_.Exception.Message)"
    }
    throw
}
finally {
    if ($null -ne $script:Process -and -not $script:Process.HasExited) {
        $script:Process.CloseMainWindow() | Out-Null
        Start-Sleep -Seconds 2
        if (-not $script:Process.HasExited) {
            $script:Process.Kill()
        }
    }
}
