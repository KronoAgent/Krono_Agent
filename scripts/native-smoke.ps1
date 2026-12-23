param([string]$Executable, [string]$Fixture, [string]$ReportDirectory)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class KronoWindowCapture {
    [StructLayout(LayoutKind.Sequential)]
    struct Input { public uint Type; public InputData Data; }
    [StructLayout(LayoutKind.Explicit)]
    struct InputData {
        [FieldOffset(0)] public Keyboard Keyboard;
        [FieldOffset(0)] public Mouse Mouse;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Keyboard { public ushort Key, Scan; public uint Flags, Time; public UIntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)]
    struct Mouse { public int X, Y; public uint Data, Flags, Time; public UIntPtr Extra; }
    [DllImport("user32.dll", SetLastError = true)]
    static extern uint SendInput(uint count, Input[] entries, int size);
    public static bool TypeText(string text) {
        var entries = new Input[text.Length * 2];
        for (int i = 0; i < text.Length; i++) {
            entries[i * 2] = new Input { Type = 1, Data = new InputData { Keyboard = new Keyboard { Scan = text[i], Flags = 4 } } };
            entries[i * 2 + 1] = new Input { Type = 1, Data = new InputData { Keyboard = new Keyboard { Scan = text[i], Flags = 6 } } };
        }
        return SendInput((uint)entries.Length, entries, Marshal.SizeOf(typeof(Input))) == entries.Length;
    }
    public static bool PressControlKey(ushort key) {
        const ushort control = 0x11;
        var entries = new Input[] {
            Key(control, 0), Key(key, 0), Key(key, 2), Key(control, 2)
        };
        return SendInput((uint)entries.Length, entries, Marshal.SizeOf(typeof(Input))) == entries.Length;
    }
    public static bool PressExtendedKey(ushort key) {
        return SendInput(2, new Input[] { Key(key, 1), Key(key, 3) }, Marshal.SizeOf(typeof(Input))) == 2;
    }
    public static bool PressAltArrow(bool left) {
        const ushort alt = 0x12;
        ushort arrow = left ? (ushort)0x25 : (ushort)0x27;
        var entries = new Input[] { Key(alt, 0), Key(arrow, 1), Key(arrow, 3), Key(alt, 2) };
        return SendInput((uint)entries.Length, entries, Marshal.SizeOf(typeof(Input))) == entries.Length;
    }
    public static bool PressSideButton(uint button) {
        return ClickMouse(0x80, 0x100, button);
    }
    public static bool ClickMouse(uint down, uint up, uint button) {
        var entries = new Input[] {
            new Input { Data = new InputData { Mouse = new Mouse { Flags = down, Data = button } } },
            new Input { Data = new InputData { Mouse = new Mouse { Flags = up, Data = button } } }
        };
        return SendInput((uint)entries.Length, entries, Marshal.SizeOf(typeof(Input))) == entries.Length;
    }
    public static bool MouseStep(uint flags, int y = 0, int x = 0) {
        var entries = new[] { new Input { Data = new InputData { Mouse = new Mouse { Flags = flags, X = x, Y = y } } } };
        return SendInput(1, entries, Marshal.SizeOf(typeof(Input))) == 1;
    }
    static Input Key(ushort key, uint flags) {
        return new Input { Type = 1, Data = new InputData { Keyboard = new Keyboard { Key = key, Flags = flags } } };
    }
    [DllImport("user32.dll")]
    public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")]
    public static extern bool SetPhysicalCursorPos(int x, int y);
    [DllImport("user32.dll")]
    public static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);
    [DllImport("user32.dll")]
    public static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
    [DllImport("user32.dll")]
    public static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    public static extern uint GetDpiForWindow(IntPtr window);
    [StructLayout(LayoutKind.Sequential)]
    struct CursorInfo { public int Size, Flags; public IntPtr Cursor; public int X, Y; }
    [DllImport("user32.dll")]
    static extern bool GetCursorInfo(ref CursorInfo info);
    [DllImport("user32.dll")]
    static extern IntPtr LoadCursor(IntPtr instance, IntPtr name);
    public static bool IsHand() { return CursorHandle() == LoadCursor(IntPtr.Zero, new IntPtr(32649)); }
    public static IntPtr CursorHandle() {
        var info = new CursorInfo { Size = Marshal.SizeOf(typeof(CursorInfo)) };
        return GetCursorInfo(ref info) ? info.Cursor : IntPtr.Zero;
    }
    public static System.Threading.Tasks.Task<bool> ObserveCursor() {
        var initial = CursorHandle();
        return System.Threading.Tasks.Task.Run(() => {
            if (initial == IntPtr.Zero) return false;
            for (var frame = 0; frame < 40; frame++) {
                System.Threading.Thread.Sleep(10);
                if (CursorHandle() != initial) return false;
            }
            return true;
        });
    }
    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo { public int Size, Left, Top, Right, Bottom, WorkLeft, WorkTop, WorkRight, WorkBottom, Flags; }
    [DllImport("user32.dll")]
    static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll")]
    static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")]
    static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, [In, Out] int[] info, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    static extern IntPtr ProbeMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
    public static System.Threading.Tasks.Task<double[]> ObserveUiLatency(IntPtr window) {
        return System.Threading.Tasks.Task.Run(() => {
            var elapsed = new System.Collections.Generic.List<double>();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 4000) {
                var before = clock.Elapsed.TotalMilliseconds;
                IntPtr result;
                ProbeMessage(window, 0, IntPtr.Zero, IntPtr.Zero, 2, 250, out result);
                elapsed.Add(clock.Elapsed.TotalMilliseconds - before);
                System.Threading.Thread.Sleep(12);
            }
            return elapsed.ToArray();
        });
    }
    public static bool HasHalfScreenMinimumWidth(IntPtr window) {
        var monitor = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
        if (!GetMonitorInfo(MonitorFromWindow(window, 2), ref monitor)) return false;
        var info = new int[10];
        IntPtr result;
        return SendMessageTimeout(window, 0x0024, IntPtr.Zero, info, 2, 2000, out result) != IntPtr.Zero &&
            info[6] == (int)Math.Ceiling((monitor.Right - monitor.Left) / 2.0);
    }
}
"@
$script:process = $null
$script:window = $null
function Launch {
    $script:process = Start-Process -FilePath $Executable -PassThru
    $deadline = (Get-Date).AddSeconds(25)
    do {
        Start-Sleep -Milliseconds 200
        $script:process.Refresh()
        if ($script:process.HasExited) { throw 'Native process exited before window appeared' }
    } while ($script:process.MainWindowHandle -eq 0 -and (Get-Date) -lt $deadline)
    if ($script:process.MainWindowHandle -eq 0) { throw 'No native top-level window' }
    $script:window = [Windows.Automation.AutomationElement]::FromHandle($script:process.MainWindowHandle)
}
function Find([string]$Value, [switch]$ByName) {
    $property = [Windows.Automation.AutomationElement]::AutomationIdProperty
    if ($ByName) { $property = [Windows.Automation.AutomationElement]::NameProperty }
    $condition = New-Object Windows.Automation.PropertyCondition($property, $Value)
    $deadline = (Get-Date).AddSeconds(20)
    do { $element = $script:window.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition); if ($element) { return $element }; Start-Sleep -Milliseconds 200 } while ((Get-Date) -lt $deadline)
    $snapshot = $script:window.FindAll([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.Condition]::TrueCondition) | ForEach-Object { $_.Current.Name }
    $snapshot | Set-Content -LiteralPath (Join-Path $ReportDirectory 'failed-controls.txt')
    throw "Native control not found: $Value. See failed-controls.txt."
}
function Invoke([string]$Value, [switch]$ByName) { $element = Find $Value -ByName:$ByName; $pattern = $element.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern); $pattern.Invoke() }
function WaitForRenderedReply([string]$Text) {
    $id = [Windows.Automation.AutomationElement]::AutomationIdProperty
    $condition = [Windows.Automation.OrCondition]::new(
        [Windows.Automation.PropertyCondition]::new($id, 'CompletedResponseBody'),
        [Windows.Automation.PropertyCondition]::new($id, 'StreamingMarkdownBlock'))
    $deadline = (Get-Date).AddSeconds(15)
    do {
        foreach ($element in $script:window.FindAll([Windows.Automation.TreeScope]::Descendants, $condition)) {
            $pattern = $null
            try {
                if ($element.TryGetCurrentPattern([Windows.Automation.TextPattern]::Pattern, [ref]$pattern) -and
                    $pattern.DocumentRange.GetText(-1).Contains($Text)) { return }
            } catch [Windows.Automation.ElementNotAvailableException] { }
        }
        Start-Sleep -Milliseconds 100
    } while ((Get-Date) -lt $deadline)
    throw "Expected response text was not rendered: $Text"
}
function TestStreamingLayout([string]$scrollPrompt) {
    SetValue 'Composer' $scrollPrompt
    Invoke 'Send' -ByName
    WaitForRenderedReply 'Scroll marker 40.'
    $scroll = (Find 'ChatTranscript').GetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern)
    $scroll.SetScrollPercent(-1, 0)
    $endBounds = WaitForBounds 'ScrollToChatBottom'
    $barId = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, 'KronoPageScrollBar')
    $transcriptBar = $script:window.FindAll([Windows.Automation.TreeScope]::Descendants, $barId) |
        ForEach-Object { $_.Current.BoundingRectangle } | Where-Object { !$_.IsEmpty } |
        Sort-Object Right -Descending | Select-Object -First 1
    if (!$transcriptBar -or $endBounds.Right -ge $transcriptBar.Left) { throw 'Scroll to bottom overlaps the scroll bar' }
    Invoke 'ScrollToChatBottom'
    $deadline = (Get-Date).AddSeconds(5)
    do { Start-Sleep -Milliseconds 100 } while ($scroll.Current.VerticalScrollPercent -lt 99.9 -and (Get-Date) -lt $deadline)
    if ($scroll.Current.VerticalScrollPercent -lt 99.9 -or (FindOptional 'ScrollToChatBottom')) {
        throw 'Scroll to bottom did not reach the end and hide the button'
    }
    Invoke '+ New chat' -ByName
    SetValue 'Composer' 'NATIVE_MARKDOWN_GROWTH'
    Invoke 'Send' -ByName
    $liveBox = Find 'MarkdownCodeBox'
    $originalBoxId = $liveBox.GetRuntimeId() -join ','
    $originalHeight = (WaitForBounds 'MarkdownCodeBox').Height
    Invoke-RestMethod -Method Post ($Fixture + '/grow-markdown') | Out-Null
    $deadline = (Get-Date).AddSeconds(5)
    do {
        $updatedBox = Find 'MarkdownCodeBox'
        $updatedHeight = $updatedBox.Current.BoundingRectangle.Height
        if ($updatedHeight -gt $originalHeight + 8) { break }
        Start-Sleep -Milliseconds 80
    } while ((Get-Date) -lt $deadline)
    if ($updatedHeight -le $originalHeight + 8 -or ($updatedBox.GetRuntimeId() -join ',') -ne $originalBoxId) {
        throw 'Streaming Markdown replaced the existing code box while growing'
    }
    Invoke-RestMethod -Method Post ($Fixture + '/start-markdown-callout') | Out-Null
    $calloutCopy = Find 'Copy callout' -ByName
    $originalCalloutId = $calloutCopy.GetRuntimeId() -join ','
    if (((Find 'MarkdownCodeBox').GetRuntimeId() -join ',') -ne $originalBoxId) {
        throw 'Streaming Markdown replaced the code box when the next block appeared'
    }
    Invoke-RestMethod -Method Post ($Fixture + '/grow-markdown-callout') | Out-Null
    $deadline = (Get-Date).AddSeconds(5)
    do {
        $calloutText = (Find 'MarkdownCallout').GetCurrentPattern([Windows.Automation.TextPattern]::Pattern).DocumentRange.GetText(-1)
        if ($calloutText -like '*New callout paragraph.*') { break }
        Start-Sleep -Milliseconds 80
    } while ((Get-Date) -lt $deadline)
    if ($calloutText -notlike '*New callout paragraph.*' -or
        ((Find 'Copy callout' -ByName).GetRuntimeId() -join ',') -ne $originalCalloutId) {
        throw 'Streaming Markdown replaced the existing callout frame while growing'
    }
    Invoke-RestMethod -Method Post ($Fixture + '/start-markdown-text') | Out-Null
    WaitForRenderedReply 'After the fixture box.'
    Start-Sleep -Milliseconds 220
    $liveTextId = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, 'StreamingMarkdownBlock')
    function FindStreamingFixtureText {
        $script:window.FindAll([Windows.Automation.TreeScope]::Descendants, $liveTextId) |
            Where-Object { ($_.GetCurrentPattern([Windows.Automation.TextPattern]::Pattern).DocumentRange.GetText(-1)) -like '*After the fixture box.*' } | Select-Object -First 1
    }
    $plainText = FindStreamingFixtureText
    $plainId = $plainText.GetRuntimeId() -join ','
    $checkCursor = $env:KRONO_SMOKE_SCOPE -eq 'stream-polish-ui'
    if ($checkCursor) {
        $bounds = $plainText.Current.BoundingRectangle
        $textPattern = $plainText.GetCurrentPattern([Windows.Automation.TextPattern]::Pattern)
        $ranges = $textPattern.DocumentRange.GetBoundingRectangles()
        $x = if ($ranges.Count -ge 4) { $ranges[0] + $ranges[2] / 2 } else { $bounds.Left + 48 }
        $y = if ($ranges.Count -ge 4) { $ranges[1] + $ranges[3] / 2 } else { $bounds.Top + $bounds.Height / 2 }
        if (!(New-Object -ComObject WScript.Shell).AppActivate($script:process.Id)) { throw 'Could not activate the streaming fixture' }
        if (![KronoWindowCapture]::SetPhysicalCursorPos([int]$x, [int]$y) -or ![KronoWindowCapture]::MouseStep(1, 0, 1)) {
            throw 'Windows did not move the pointer onto the streamed text'
        }
        Start-Sleep -Milliseconds 160
        $cursorObservation = [KronoWindowCapture]::ObserveCursor()
    }
    Invoke-RestMethod -Method Post ($Fixture + '/grow-markdown-text') | Out-Null
    WaitForRenderedReply 'Additional streamed text.'
    if (((FindStreamingFixtureText).GetRuntimeId() -join ',') -ne $plainId) {
        throw 'Streaming Markdown replaced the selectable text surface during an update'
    }
    if ($checkCursor -and !$cursorObservation.GetAwaiter().GetResult()) { throw 'The pointer changed shape during a streaming update' }
    Invoke-RestMethod -Method Post ($Fixture + '/finish-markdown') | Out-Null
    WaitForRenderedReply 'After the fixture box.'
}
function InvokeAttachmentPath {
    $button = Find 'Attach path' -ByName
    $deadline = (Get-Date).AddSeconds(5)
    do {
        if ($button.Current.IsEnabled) {
            try {
                $button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
                return
            } catch {
                if ($_.FullyQualifiedErrorId -ne 'ElementNotEnabledException') { throw }
            }
        }
        Start-Sleep -Milliseconds 50
    } while ((Get-Date) -lt $deadline)
    throw 'Attach path did not become enabled after setting AttachmentPath'
}
function PressEnterOn([string]$Id) {
    $shell = New-Object -ComObject WScript.Shell
    # Activating the main window can take keyboard focus away from the open dialog.
    if ($Id -notin @('AttachmentPath', 'ScheduleFirstRun', 'ProviderEndpoint', 'ProviderKey', 'ModelSelector', 'TerminalInput', 'BrowserAddress', 'BrowserFindInput') -and !$shell.AppActivate($script:process.Id)) { throw 'Could not activate the app for keyboard input' }
    if ($Id -eq 'PasswordInput') {
        (Find 'EmailInput').SetFocus()
        Start-Sleep -Milliseconds 150
        $shell.SendKeys('{TAB}')
        Start-Sleep -Milliseconds 150
    } else {
        (Find $Id).SetFocus()
    }
    $shell.SendKeys('{ENTER}')
}
function SetValue([string]$Id, [string]$Value) { $element = Find $Id; $pattern = $element.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern); $pattern.SetValue($Value) }
function SelectNav([string]$Name) {
    $condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $Name)
    $deadline = (Get-Date).AddSeconds(20)
    do {
        foreach ($element in $script:window.FindAll([Windows.Automation.TreeScope]::Descendants, $condition)) {
            $pattern = $null
            if (!$element.TryGetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern, [ref]$pattern)) { continue }
            if (!$pattern.Current.IsSelected) {
                $pattern.Select()
                Start-Sleep -Milliseconds 400
            }
            return
        }
        Start-Sleep -Milliseconds 100
    } while ((Get-Date) -lt $deadline)
    throw "Navigation item '$Name' not found"
}
function OpenSideChatFromMenu {
    $list = Find 'ChatList'
    $selection = $list.GetCurrentPattern([Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
    if ($selection.Count -ne 1) { throw 'Expected one selected chat' }
    $condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, 'Chat actions')
    $actions = $selection[0].FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
    if (!$actions) { throw 'The selected chat has no actions button' }
    ($actions.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)).Invoke()
    Invoke 'Start a linked conversation' -ByName
}
function SelectSettingsCategory([string]$Name) {
    $rail = Find 'SettingsCategories'
    $condition = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, $Name)
    $item = $rail.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
    if (!$item) { throw "Settings category not found: $Name" }
    ($item.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)).Select()
}
function SelectChoice([string]$Id, [string]$Name, [switch]$ClosesOwner) {
    $box = Find $Id
    $popup = $box.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
    $condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $Name, [Windows.Automation.PropertyConditionFlags]::IgnoreCase)
    $deadline = (Get-Date).AddSeconds(10)
    do {
        if ($popup.Current.ExpandCollapseState -ne [Windows.Automation.ExpandCollapseState]::Expanded) { $popup.Expand() }
        foreach ($item in $script:window.FindAll([Windows.Automation.TreeScope]::Descendants, $condition)) {
            $selection = $null
            if (!$item.Current.IsOffscreen -and $item.Current.ClassName -like '*ComboBoxItem' -and $item.TryGetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern, [ref]$selection)) {
                $selection.Select()
                if ($ClosesOwner) { return }
                $selected = $box.GetCurrentPattern([Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
                if ($selected.Count -eq 1 -and $selected[0].Current.Name -eq $Name) {
                    if ($popup.Current.ExpandCollapseState -eq [Windows.Automation.ExpandCollapseState]::Expanded) { $popup.Collapse() }
                    return
                }
            }
        }
        Start-Sleep -Milliseconds 100
    } while ((Get-Date) -lt $deadline)
    throw "Choice '$Name' did not appear in '$Id'"
}
function UseFixtureModel {
    SelectNav 'Settings'
    SelectSettingsCategory 'Models'
    # Make the cloud fixture selection explicit even when OpenAI is already displayed during local discovery.
    SelectChoice 'Provider' 'Anthropic'
    SelectChoice 'Provider' 'OpenAI'
    if (!$script:testedModelKeyInput) {
        if (!(New-Object -ComObject WScript.Shell).AppActivate($script:process.Id)) { throw 'Could not activate the models fixture' }
        $key = WaitForBounds 'ProviderKey'
        [KronoWindowCapture]::SetCursorPos([int]($key.Left + $key.Width / 2), [int]($key.Top + $key.Height / 2)) | Out-Null
        if (![KronoWindowCapture]::ClickMouse(2, 4, 0)) { throw 'Windows did not click the API-key field' }
        $deadline = (Get-Date).AddSeconds(3)
        do {
            if ((Find 'ProviderKey').Current.HasKeyboardFocus) { break }
            Start-Sleep -Milliseconds 50
        } while ((Get-Date) -lt $deadline)
        if (!(Find 'ProviderKey').Current.HasKeyboardFocus) { throw 'The API-key field did not receive focus on click' }
        if (![KronoWindowCapture]::TypeText('fixture-provider-key')) { throw 'Windows did not type into the API-key field' }
        $script:testedModelKeyInput = $true
    } else {
        SetValue 'ProviderKey' 'fixture-provider-key'
    }
    Invoke 'Save key' -ByName
    $newer = Find 'gpt-native-fixture-model' -ByName
    $older = Find 'gpt-5-mini' -ByName
    if ($newer.Current.BoundingRectangle.Top -ge $older.Current.BoundingRectangle.Top) { throw 'The model catalog is not newest-first' }
    foreach ($id in @('gpt-image-1', 'gpt-4o-search-preview')) {
        $query = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $id)
        if ($script:window.FindFirst([Windows.Automation.TreeScope]::Descendants, $query)) { throw "Specialized model $id appeared in the catalog" }
    }
    if (!$script:testedNavigationHint) {
        $nav = WaitForBounds 'Nav-settings'
        [KronoWindowCapture]::SetCursorPos([int]($nav.Left + $nav.Width / 2), [int]($nav.Top + $nav.Height / 2)) | Out-Null
        [KronoWindowCapture]::mouse_event(1, 1, 0, 0, [UIntPtr]::Zero)
        if (!(TestToolTip 'Settings' 3000)) { throw 'The sidebar did not use the shared tooltip' }
        $script:testedNavigationHint = $true
    }
    SelectConfiguredModel 'gpt-native-fixture-model'
}
function TestLiveMarkdown {
    SelectSettingsCategory 'Instructions'
    $rtlWord = "$([char]0x05E2)$([char]0x05D5)$([char]0x05DC)$([char]0x05DD)"
    $markdown = "# Title`n`n**Bold phrase** and *italic phrase*`n`n++Underlined phrase++`n`n**outer _inner_ end**`n`n$([char]0x05E9)$([char]0x05DC)$([char]0x05D5)$([char]0x05DD) $([char]::ConvertFromUtf32(0x1F642)) marker|end`n`n$rtlWord"
    Invoke 'Edit global instructions' -ByName
    SetValue 'GlobalInstructions' $markdown
    Invoke 'Save instructions' -ByName
    SelectSettingsCategory 'Appearance'
    SetToggle 'LiveMarkdownEditing' On
    SelectSettingsCategory 'Instructions'
    Invoke 'Edit global instructions' -ByName
    $editor = Find 'GlobalInstructions'
    $pattern = $editor.GetCurrentPattern([Windows.Automation.TextPattern]::Pattern)
    $bold = $null
    $deadline = (Get-Date).AddSeconds(5)
    do {
        $bold = $pattern.DocumentRange.FindText('Bold phrase', $false, $false)
        if ($bold -and $bold.GetAttributeValue([Windows.Automation.TextPattern]::FontWeightAttribute) -ge 600) { break }
        Start-Sleep -Milliseconds 100
    } while ((Get-Date) -lt $deadline)
    if (!$bold -or $bold.GetAttributeValue([Windows.Automation.TextPattern]::FontWeightAttribute) -lt 600) { throw 'Bold Markdown was not rendered inside the editor' }
    $italic = $pattern.DocumentRange.FindText('italic phrase', $false, $false)
    if (!$italic -or $italic.GetAttributeValue([Windows.Automation.TextPattern]::IsItalicAttribute) -ne $true) { throw 'Italic Markdown was not rendered' }
    $underline = $pattern.DocumentRange.FindText('Underlined phrase', $false, $false)
    if (!$underline -or $underline.GetAttributeValue([Windows.Automation.TextPattern]::UnderlineStyleAttribute).ToString() -eq 'None') { throw 'Underline Markdown was not rendered' }
    $nested = $pattern.DocumentRange.FindText('inner', $false, $false)
    if (!$nested -or $nested.GetAttributeValue([Windows.Automation.TextPattern]::FontWeightAttribute) -lt 600 -or
        $nested.GetAttributeValue([Windows.Automation.TextPattern]::IsItalicAttribute) -ne $true) { throw 'Nested Markdown lost its enclosing style' }
    Capture 'native-markdown-editor.png'
    if (!(New-Object -ComObject WScript.Shell).AppActivate($script:process.Id)) { throw 'Could not activate the live Markdown editor' }
    $editor.SetFocus()
    $caret = $bold.Clone()
    $caret.MoveEndpointByRange([Windows.Automation.Text.TextPatternRangeEndpoint]::End, $bold, [Windows.Automation.Text.TextPatternRangeEndpoint]::Start)
    $caret.Move([Windows.Automation.Text.TextUnit]::Character, 3) | Out-Null
    $caret.Select()
    Capture 'native-markdown-caret.png'
    (New-Object -ComObject WScript.Shell).SendKeys('X')
    $deadline = (Get-Date).AddSeconds(5)
    do {
        $typed = $pattern.DocumentRange.FindText('BolXd phrase', $false, $false)
        if ($typed -and $typed.GetAttributeValue([Windows.Automation.TextPattern]::FontWeightAttribute) -ge 600) { break }
        Start-Sleep -Milliseconds 100
    } while ((Get-Date) -lt $deadline)
    if (!$typed -or $typed.GetAttributeValue([Windows.Automation.TextPattern]::FontWeightAttribute) -lt 600) { throw ('Typing did not preserve the live Markdown formatting. Editor: ' + ($pattern.DocumentRange.GetText(-1) | ConvertTo-Json -Compress)) }
    $markdown = $markdown.Replace('Bold phrase', 'BolXd phrase')
    $pattern = (Find 'GlobalInstructions').GetCurrentPattern([Windows.Automation.TextPattern]::Pattern)
    $target = $pattern.DocumentRange.FindText('marker', $false, $false)
    if (!$target) { throw 'The mixed-direction Markdown test line was missing' }
    $caret = $target.Clone()
    $caret.MoveEndpointByRange([Windows.Automation.Text.TextPatternRangeEndpoint]::End, $target, [Windows.Automation.Text.TextPatternRangeEndpoint]::Start)
    $caret.Move([Windows.Automation.Text.TextUnit]::Character, 3) | Out-Null
    $caret.Select()
    (New-Object -ComObject WScript.Shell).SendKeys(' ')
    Start-Sleep -Milliseconds 220
    (New-Object -ComObject WScript.Shell).SendKeys('7')
    $deadline = (Get-Date).AddSeconds(5)
    do {
        $typed = $pattern.DocumentRange.FindText('mar 7ker|end', $false, $false)
        if (!$typed) { Start-Sleep -Milliseconds 100 }
    } while (!$typed -and (Get-Date) -lt $deadline)
    if (!$typed) { throw 'The character after a space moved in the mixed-direction Markdown line' }
    $markdown = $markdown.Replace('marker|end', 'mar 7ker|end')
    $rtlCaret = $pattern.DocumentRange.FindText($rtlWord, $false, $false)
    $rtlCaret.MoveEndpointByRange([Windows.Automation.Text.TextPatternRangeEndpoint]::Start, $rtlCaret, [Windows.Automation.Text.TextPatternRangeEndpoint]::End)
    $rtlCaret.Select()
    (New-Object -ComObject WScript.Shell).SendKeys(' ')
    Start-Sleep -Milliseconds 220
    (New-Object -ComObject WScript.Shell).SendKeys('7')
    $deadline = (Get-Date).AddSeconds(5)
    do {
        $typed = $pattern.DocumentRange.FindText($rtlWord + ' 7', $false, $false)
        if (!$typed) { Start-Sleep -Milliseconds 100 }
    } while (!$typed -and (Get-Date) -lt $deadline)
    if (!$typed) { throw 'The character after a trailing space moved in the Hebrew Markdown line' }
    $markdown = $markdown.Replace($rtlWord, $rtlWord + ' 7')
    Invoke 'Save instructions' -ByName
    SelectSettingsCategory 'Appearance'
    SetToggle 'LiveMarkdownEditing' Off
    SelectSettingsCategory 'Instructions'
    Invoke 'Edit global instructions' -ByName
    $editor = Find 'GlobalInstructions'
    $value = $editor.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
    $plain = $value.Current.Value
    if (($plain -replace "`r`n?", "`n") -ne $markdown) { throw ('Toggling live Markdown changed the editable source from ' + ($markdown | ConvertTo-Json -Compress) + ' to ' + ($plain | ConvertTo-Json -Compress)) }
    $before = 'abcdefghijklmnopqrstuvwxyz' * 2
    SetValue 'GlobalInstructions' ($before + '|end')
    $editor.SetFocus()
    Start-Sleep -Milliseconds 300
    $pattern = $editor.GetCurrentPattern([Windows.Automation.TextPattern]::Pattern)
    $marker = $pattern.DocumentRange.FindText('|', $false, $false).GetBoundingRectangles()
    [KronoWindowCapture]::SetCursorPos([int][Math]::Ceiling($marker[0].Left), [int]($marker[0].Top + $marker[0].Height / 2)) | Out-Null
    [KronoWindowCapture]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero)
    [KronoWindowCapture]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds 100
    (New-Object -ComObject WScript.Shell).SendKeys(' ')
    Start-Sleep -Milliseconds 220
    (New-Object -ComObject WScript.Shell).SendKeys('7')
    $deadline = (Get-Date).AddSeconds(3)
    while ($value.Current.Value -eq ($before + '|end') -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 50 }
    if ($value.Current.Value -cne ($before + ' 7|end')) {
        Capture 'native-caret-click-failure.png' -Screen
        throw "Instructions caret click at $($marker[0]) in $($editor.Current.BoundingRectangle) produced '$($value.Current.Value)'"
    }
    function TestInputUndo {
        $editor = Find 'GlobalInstructions'
        $pattern = $editor.GetCurrentPattern([Windows.Automation.TextPattern]::Pattern)
        $editor.SetFocus()
        $pattern.DocumentRange.Select()
        if (![KronoWindowCapture]::TypeText('prefix selected suffix')) { throw 'Could not prepare the undo test editor' }
        Start-Sleep -Milliseconds 200
        $url = 'https://example.test/undo'
        Set-Clipboard -Value $url
        $keys = New-Object -ComObject WScript.Shell
        if (!$keys.AppActivate($script:process.Id)) { throw 'Could not activate the Markdown editor for paste' }
        $selected = $pattern.DocumentRange.FindText('selected', $false, $false)
        $bounds = $selected.GetBoundingRectangles()[0]
        [KronoWindowCapture]::SetCursorPos([int]($bounds.Left + $bounds.Width / 2), [int]($bounds.Top + $bounds.Height / 2)) | Out-Null
        [KronoWindowCapture]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero)
        [KronoWindowCapture]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
        Start-Sleep -Milliseconds 125
        $selected.Select()
        Start-Sleep -Milliseconds 200
        if (![KronoWindowCapture]::PressControlKey(0x56)) { throw 'Could not press Ctrl+V' }
        $deadline = (Get-Date).AddSeconds(5)
        while (!$pattern.DocumentRange.FindText($url, $false, $false) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 100 }
        if (!$pattern.DocumentRange.FindText($url, $false, $false)) {
            $focused = [Windows.Automation.AutomationElement]::FocusedElement
            Capture 'native-markdown-paste-failed.png' -Screen
            throw ('The undo test link was not pasted. Focus: ' + $focused.Current.AutomationId + '/' + $focused.Current.ClassName +
                '. App in foreground: ' + ([KronoWindowCapture]::GetForegroundWindow() -eq $script:process.MainWindowHandle) +
                '. Editor: ' + ($pattern.DocumentRange.GetText(-1) | ConvertTo-Json -Compress))
        }
        if (![KronoWindowCapture]::PressControlKey(0x5a)) { throw 'Could not press Ctrl+Z' }
        Start-Sleep -Milliseconds 200
        if ($pattern.DocumentRange.FindText($url, $false, $false) -or
            !$pattern.DocumentRange.FindText('prefix selected suffix', $false, $false) -or
            $pattern.GetSelection()[0].GetText(-1) -ne 'selected') {
            throw ("Paste undo produced text {0} and selection {1}" -f $pattern.DocumentRange.GetText(-1), $pattern.GetSelection()[0].GetText(-1))
        }
        if (![KronoWindowCapture]::PressControlKey(0x59)) { throw 'Could not press Ctrl+Y' }
        Start-Sleep -Milliseconds 200
        $link = $pattern.DocumentRange.FindText($url, $false, $false)
        if (!$link) { throw 'Redo did not restore the pasted link' }
        $link.Select()
        $keys.SendKeys('{DELETE}')
        $deadline = (Get-Date).AddSeconds(3)
        while ($pattern.DocumentRange.FindText($url, $false, $false) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 75 }
        if ($pattern.DocumentRange.FindText($url, $false, $false)) { throw 'The selected link was not deleted' }
        if (![KronoWindowCapture]::PressControlKey(0x5a)) { throw 'Could not press Ctrl+Z' }
        Start-Sleep -Milliseconds 200
        if ($pattern.GetSelection()[0].GetText(-1) -ne $url) {
            throw ("Delete undo produced text {0} and selection {1}" -f $pattern.DocumentRange.GetText(-1), $pattern.GetSelection()[0].GetText(-1))
        }
        $pattern.DocumentRange.Select()
        if (![KronoWindowCapture]::TypeText('base')) { throw 'Could not prepare the typing test' }
        Start-Sleep -Milliseconds 200
        $caret = $pattern.DocumentRange.FindText('base', $false, $false)
        $caret.MoveEndpointByRange([Windows.Automation.Text.TextPatternRangeEndpoint]::Start, $caret, [Windows.Automation.Text.TextPatternRangeEndpoint]::End)
        $caret.Select()
        Start-Sleep -Milliseconds 650
        if (![KronoWindowCapture]::TypeText('ab')) { throw 'Could not enter the first typing group' }
        Start-Sleep -Milliseconds 700
        if (![KronoWindowCapture]::TypeText('cd')) { throw 'Could not enter the second typing group' }
        Start-Sleep -Milliseconds 150
        $beforeUndo = $pattern.DocumentRange.GetText(-1).Trim()
        if ($beforeUndo -ne 'baseabcd') { throw "The typing test did not enter the expected text: $beforeUndo" }
        if (![KronoWindowCapture]::PressControlKey(0x5a)) { throw 'Could not press Ctrl+Z' }
        Start-Sleep -Milliseconds 200
        $afterUndo = $pattern.DocumentRange.GetText(-1).Trim()
        if ($afterUndo -ne 'baseab') { throw "Undo did not group the most recent typing: $afterUndo" }
        if (![KronoWindowCapture]::PressControlKey(0x5a)) { throw 'Could not press Ctrl+Z' }
        Start-Sleep -Milliseconds 200
        if ($pattern.DocumentRange.GetText(-1).Trim() -ne 'base') { throw 'Undo did not preserve the earlier typing group' }
    }
    TestInputUndo
    Invoke 'Cancel' -ByName
    SelectSettingsCategory 'Appearance'
    SetToggle 'LiveMarkdownEditing' On
    SelectSettingsCategory 'Instructions'
    Invoke 'Edit global instructions' -ByName
    TestInputUndo
    Invoke 'Cancel' -ByName
    SelectSettingsCategory 'Appearance'
    SetToggle 'LiveMarkdownEditing' Off
    SelectSettingsCategory 'Instructions'
    Invoke 'Edit global instructions' -ByName
    SetValue 'GlobalInstructions' $markdown
    Invoke 'Save instructions' -ByName
    Capture 'native-markdown-saved.png'
}
function SelectConfiguredModel([string]$Name) {
    SelectNav 'Chats'
    if ((Find 'ComposerModelButton').Current.Name -eq $Name) { return }
    OpenChatModelPicker
    SelectChoice 'QuickChatModelPicker' $Name
    $deadline = (Get-Date).AddSeconds(5)
    while ((Find 'ComposerModelButton').Current.Name -ne $Name -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 100 }
    if ((Find 'ComposerModelButton').Current.Name -ne $Name) { throw "The chat did not select $Name" }
    Invoke 'ComposerModelButton'
}
function OpenChatModelPicker {
    if (!(FindOptional 'QuickChatModelPicker')) { Invoke 'ComposerModelButton' }
    $picker = Find 'QuickChatModelPicker'
    $deadline = (Get-Date).AddSeconds(15)
    while (!$picker.Current.IsEnabled -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 100 }
    if (!$picker.Current.IsEnabled) { throw 'The chat model list did not load' }
}
function WaitForBounds([string]$Id) {
    $deadline = (Get-Date).AddSeconds(5)
    do {
        $element = FindOptional $Id
        if ($element) {
            $bounds = $element.Current.BoundingRectangle
            if (!$bounds.IsEmpty -and $bounds.Width -gt 0 -and $bounds.Height -gt 0) { return $bounds }
        }
        Start-Sleep -Milliseconds 100
    } while ((Get-Date) -lt $deadline)
    throw "No screen bounds for $Id"
}
function RightClick([string]$Id) {
    if ([KronoWindowCapture]::GetForegroundWindow() -ne $script:process.MainWindowHandle -and
        !(New-Object -ComObject WScript.Shell).AppActivate($script:process.Id)) { throw "Could not activate the window to right-click $Id" }
    Start-Sleep -Milliseconds 150
    $bounds = WaitForBounds $Id
    if (![KronoWindowCapture]::SetCursorPos([int]($bounds.Left + $bounds.Width / 2), [int]($bounds.Top + $bounds.Height / 2))) {
        throw "Could not move the pointer to $Id"
    }
    if (![KronoWindowCapture]::ClickMouse(8, 16, 0)) { throw "Windows did not inject the right click on $Id" }
}
function DragGameCell([int]$From, [int]$To) {
    $source = WaitForBounds ('GameCell' + $From)
    $target = WaitForBounds ('GameCell' + $To)
    $x = $source.Left + $source.Width / 2
    $y = $source.Top + $source.Height / 2
    $dx = $target.Left + $target.Width / 2 - $x
    $dy = $target.Top + $target.Height / 2 - $y
    [KronoWindowCapture]::SetCursorPos([int]$x, [int]$y) | Out-Null
    [KronoWindowCapture]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero)
    try {
        foreach ($fraction in @(0.25, 0.5, 0.75, 1.0)) {
            Start-Sleep -Milliseconds 30
            [KronoWindowCapture]::SetCursorPos([int]($x + $dx * $fraction), [int]($y + $dy * $fraction)) | Out-Null
        }
    } finally { [KronoWindowCapture]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero) }
}
function WaitTicTurn {
    $deadline = (Get-Date).AddSeconds(5)
    do {
        $state = ((Invoke-RestMethod ($Fixture + '/game-proof')).saves | Where-Object game -eq 'Tic-Tac-Toe').state
        if ($null -ne $state -and $state.BotAt -eq 0) {
            return (1..8 | Where-Object { $state.Board[$_] -eq 0 } | Select-Object -First 1)
        }
        Start-Sleep -Milliseconds 100
    } while ((Get-Date) -lt $deadline)
    throw 'Tic-tac-toe did not finish its bot turn'
}
function FindOptional([string]$Id) {
    $condition = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::AutomationIdProperty, $Id)
    try { $script:window.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition) } catch { if ($_.FullyQualifiedErrorId -notmatch 'ElementNotAvailableException') { throw } }
}
function OpenGameTile([int]$Index, [string]$Choice = 'Load save', [switch]$RequireChoice) {
    Invoke ('GameTile' + $Index)
    $deadline = (Get-Date).AddSeconds(8)
    do {
        if (FindOptional 'GameSaveChoice') { Invoke $Choice -ByName; if ($Choice -ne 'Cancel') { Find 'GameStatus' | Out-Null }; return }
        if (FindOptional 'GameStatus') { if ($RequireChoice) { throw 'A saved game opened without offering a choice' }; return }
        Start-Sleep -Milliseconds 80
    } while ((Get-Date) -lt $deadline)
    throw ('Game did not open: ' + $Index)
}
function SelectGame([string]$Name) {
    $games = @('Snake','Tic-Tac-Toe','2048','Minesweeper','Connect Four','Breakout','Memory Match','Pong','Lights Out','Simon','Odd Color','Orbit','Reversi','Sudoku','Stack','Color Gauntlet','Maze Chase','Flap','Darts','Jigsaw','Block Fit','Falling Blocks','Sand Blocks','Solitaire')
    $index = [Array]::IndexOf($games, $Name)
    if ($index -lt 0) { throw ('Unknown fixture game: ' + $Name) }
    Invoke 'GameLibraryBack'
    OpenGameTile $index
}
function Toggle([string]$Id) { (Find $Id).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle(); Start-Sleep -Milliseconds 150 }
function SetToggle([string]$Id, [Windows.Automation.ToggleState]$State) {
    $deadline = (Get-Date).AddSeconds(5)
    do {
        try {
            $element = Find $Id
            $pattern = $element.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
            if ($pattern.Current.ToggleState -eq $State) { return }
            $pattern.Toggle()
        } catch {
            if ($_.Exception.InnerException -isnot [Windows.Automation.ElementNotAvailableException] -and
                $_.Exception.InnerException -isnot [ObjectDisposedException]) { throw }
        }
        Start-Sleep -Milliseconds 150
    } while ((Get-Date) -lt $deadline)
    throw "Toggle '$Id' did not reach '$State'"
}
function WaitColorInput([int]$Round) {
    $deadline = (Get-Date).AddSeconds(15)
    do { Start-Sleep -Milliseconds 100; $ready = (Find 'Use color' -ByName).Current.IsEnabled } while (!$ready -and (Get-Date) -lt $deadline)
    if (!$ready -or (Find 'GameStatus').Current.Name -notmatch "^Recreate color $Round/5") { throw "Gauntlet did not begin reconstruction for round $Round" }
}
function GameCards {
    for ($attempt = 0; $attempt -lt 5; $attempt++) {
        try {
            $ids = $script:window.FindAll([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.Condition]::TrueCondition) | Where-Object { $_.Current.AutomationId -match '^GameTile[0-9]+$' } | ForEach-Object { $_.Current.AutomationId } | Select-Object -Unique
            return $ids
        } catch { if ($_.FullyQualifiedErrorId -notmatch 'ElementNotAvailableException') { throw }; Start-Sleep -Milliseconds 100 }
    }
}
function AssertGameCards([string[]]$Expected, [string]$Label) {
    $target = ($Expected | Sort-Object) -join ','; $deadline = (Get-Date).AddSeconds(4)
    do { $actual = ((GameCards) | Sort-Object) -join ','; if ($actual -eq $target) { return }; Start-Sleep -Milliseconds 100 } while ((Get-Date) -lt $deadline)
    throw ('Unexpected ' + $Label + ' cards: ' + $actual)
}
function AttachFixture([string]$Path) {
    Invoke 'Attach files…' -ByName
    SetValue 'AttachmentPath' $Path
    $deadline = (Get-Date).AddSeconds(5)
    do {
        $submit = Find 'Attach path' -ByName
        if ($submit.Current.IsEnabled) { break }
        Start-Sleep -Milliseconds 100
    } while ((Get-Date) -lt $deadline)
    if (!$submit.Current.IsEnabled) { throw 'The attachment path did not enable submission' }
    $submit.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Find ('Remove ' + [IO.Path]::GetFileName($Path)) -ByName | Out-Null
}
function CloseApp {
    if (!$script:process -or $script:process.HasExited) { return }
    $script:process.CloseMainWindow() | Out-Null
    if (!$script:process.WaitForExit(5000)) {
        Stop-Process -InputObject $script:process
        if (!$script:process.WaitForExit(5000)) { throw 'Native process did not exit' }
    }
}
function Capture([string]$Name, [switch]$Screen) {
    Start-Sleep -Milliseconds 200
    $deadline = (Get-Date).AddSeconds(5)
    do {
        $script:process.Refresh()
        if ($script:process.HasExited) { throw "Krono exited before capturing $Name." }
        $bounds = $script:window.Current.BoundingRectangle
        if (!$bounds.IsEmpty -and $bounds.Width -ge 1 -and $bounds.Height -ge 1) { break }
        Start-Sleep -Milliseconds 100
    } while ((Get-Date) -lt $deadline)
    if ($bounds.IsEmpty -or $bounds.Width -lt 1 -or $bounds.Height -lt 1) {
        throw "Krono did not expose usable window bounds for $Name."
    }
    $bitmap = New-Object Drawing.Bitmap([int]$bounds.Width, [int]$bounds.Height)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    if ($Screen) {
        $graphics.CopyFromScreen([int]$bounds.Left, [int]$bounds.Top, 0, 0, $bitmap.Size)
    } else {
        $dc = $graphics.GetHdc()
        try {
            if (![KronoWindowCapture]::PrintWindow($script:process.MainWindowHandle, $dc, 2)) {
                throw 'Could not capture the Krono window.'
            }
        } finally { $graphics.ReleaseHdc($dc) }
    }
    $bitmap.Save((Join-Path $ReportDirectory $Name), [Drawing.Imaging.ImageFormat]::Png)
    $graphics.Dispose(); $bitmap.Dispose()
}
function MoveToNavigationButton([string]$Id) {
    $bounds = WaitForBounds $Id
    if (![KronoWindowCapture]::SetCursorPos([int]($bounds.Left + $bounds.Width / 2), [int]($bounds.Top + $bounds.Height / 2))) {
        throw "Could not move the pointer to $Id"
    }
    [KronoWindowCapture]::mouse_event(1, 1, 0, 0, [UIntPtr]::Zero)
}
function CaptureNavigationHover([string]$Id, [string]$FileName) {
    $shortcut = if ($Id -eq 'AppBack') { 'Alt+Left' } else { 'Alt+Right' }
    $action = if ($Id -eq 'AppBack') { 'Go back' } else { 'Go forward' }
    Find "$action ($shortcut)" -ByName | Out-Null
    Start-Sleep -Milliseconds 1000
    Capture $FileName -Screen
    $duplicate = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $shortcut)
    if ($script:window.FindFirst([Windows.Automation.TreeScope]::Descendants, $duplicate)) {
        throw "A second tooltip displayed $shortcut"
    }
}
function ClickNavigationButton([string]$Id, [switch]$CaptureHover) {
    if (!(Find $Id).Current.IsEnabled) { throw "Expected $Id to be enabled" }
    MoveToNavigationButton $Id
    Start-Sleep -Milliseconds 150
    if ($CaptureHover) { CaptureNavigationHover $Id "native-$Id-hover.png" }
    if (![KronoWindowCapture]::ClickMouse(2, 4, 0)) { throw "Windows did not send a click to $Id" }
}
function TestToolTip([string]$Label, [int]$Timeout) {
    $id = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, 'KronoHoverHint')
    $name = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $Label)
    $condition = [Windows.Automation.AndCondition]::new($id, $name)
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        if ($script:window.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)) { return $true }
        Start-Sleep -Milliseconds 10
    } while ($clock.ElapsedMilliseconds -lt $Timeout)
    return $false
}
function TestTooltipHandoff {
    function MoveTestPointer($element) {
        if ([KronoWindowCapture]::GetForegroundWindow() -ne $script:process.MainWindowHandle) { throw 'Krono lost foreground before the tooltip test' }
        $rect = $element.Current.BoundingRectangle
        if (![KronoWindowCapture]::SetCursorPos([int]($rect.Left + $rect.Width / 2), [int]($rect.Top + $rect.Height / 2))) {
            throw 'Could not move the mouse to the tooltip target'
        }
        [KronoWindowCapture]::mouse_event(1, 1, 0, 0, [UIntPtr]::Zero)
    }
    MoveTestPointer (Find 'Search Google or enter an address' -ByName)
    Start-Sleep -Milliseconds 650
    $back = Find 'BrowserToolbarBack'
    $forward = Find 'BrowserToolbarForward'
    MoveTestPointer $back
    if ($env:KRONO_SMOKE_SCOPE -eq 'tooltip-input-ui' -and (TestToolTip 'Back' 140)) { throw 'The first tooltip omitted its initial delay' }
    if (!(TestToolTip 'Back' 3000)) { Capture 'tooltip-failure.png' -Screen; throw 'The first tooltip did not open' }
    MoveTestPointer $forward
    # Keep the strict timing check in the focused pointer test, independent of CI UI Automation latency.
    $handoffTimeout = if ($env:KRONO_SMOKE_SCOPE -eq 'tooltip-input-ui') { 300 } else { 3000 }
    if (!(TestToolTip 'Forward' $handoffTimeout)) { Capture 'tooltip-failure.png' -Screen; throw 'The replacement tooltip did not open' }
    MoveTestPointer (Find 'Search Google or enter an address' -ByName)
    Start-Sleep -Milliseconds 650
    MoveTestPointer $back
    if ($env:KRONO_SMOKE_SCOPE -eq 'tooltip-input-ui' -and (TestToolTip 'Back' 140)) { throw 'The tooltip delay did not recover after leaving the controls' }
    MoveTestPointer (Find 'Search Google or enter an address' -ByName)
}
function TestWorkspaceInputs {
    $shell = New-Object -ComObject WScript.Shell
    if (!$shell.AppActivate($script:process.Id)) { throw 'Could not activate the terminal window' }
    SelectNav 'Terminal'
    Start-Sleep -Seconds 2
    $currentTerminal = FindOptional 'TerminalOutput'
    if (!$currentTerminal -or $currentTerminal.Current.Name -ne 'PowerShell terminal') { Invoke 'WorkspaceAddTab' }
    $terminal = Find 'PowerShell terminal' -ByName
    $deadline = (Get-Date).AddSeconds(5)
    while (!$terminal.Current.HasKeyboardFocus -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 100 }
    if (!$terminal.Current.HasKeyboardFocus) { throw 'The terminal did not receive focus automatically' }
    $shell.SendKeys('6*7{ENTER}')
    $deadline = (Get-Date).AddSeconds(10)
    do { Start-Sleep -Milliseconds 200; $output = Find 'TerminalOutput'; $text = ($output.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)).Current.Value } while ($text -notmatch '42' -and (Get-Date) -lt $deadline)
    Capture 'native-terminal.png'
    if ($text -notmatch '42') { throw ('Native PTY did not produce 42. Terminal output: ' + $text) }
    $close = Find 'Close tab' -ByName
    $bounds = $close.Current.BoundingRectangle
    [KronoWindowCapture]::SetCursorPos([int]($bounds.Left + $bounds.Width / 2), [int]($bounds.Top + $bounds.Height / 2)) | Out-Null
    Start-Sleep -Milliseconds 700
    $toolTip = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::ToolTip)
    foreach ($tip in $script:window.FindAll([Windows.Automation.TreeScope]::Descendants, $toolTip)) {
        if ($tip.Current.Name -match 'Ctrl\s*\+\s*F4') { throw 'The terminal close shortcut hint is still showing' }
    }
    Capture 'native-terminal-close-hover.png'
    if ($env:KRONO_SMOKE_SCOPE -eq 'runtime-workspaces') {
        Invoke 'Close tab' -ByName
        SelectNav 'Chats'
        SelectNav 'Terminal'
        $replacement = Find 'TerminalOutput'
        if (($replacement.GetRuntimeId() -join ',') -eq ($output.GetRuntimeId() -join ',')) { throw 'Terminal reused its closed session' }
    }
    SelectNav 'Browser'
    Find 'Search Google or enter an address' -ByName | Out-Null
    1..3 | ForEach-Object { Invoke 'Reload' -ByName }
    Find 'Search Google or enter an address' -ByName | Out-Null
    Capture 'native-browser-new-tab.png'
    $deadline = (Get-Date).AddSeconds(30)
    do {
        Start-Sleep -Milliseconds 200
        $browserAddress = Find 'BrowserAddress'
    } while (!$browserAddress.Current.IsEnabled -and (Get-Date) -lt $deadline)
    if (!$browserAddress.Current.IsEnabled) { throw 'Browser initialization did not finish' }
    TestTooltipHandoff
    SetValue 'BrowserAddress' ($Fixture + '/probe')
    PressEnterOn 'BrowserAddress'
    Find 'Native browser fixture' -ByName | Out-Null
    $deadline = (Get-Date).AddSeconds(5)
    do { Start-Sleep -Milliseconds 100; $assertions = Invoke-RestMethod ($Fixture + '/assertions') } while (!$assertions.browserIsolated -and (Get-Date) -lt $deadline)
    if (!$assertions.browserIsolated) { throw 'Browser fixture did not prove host API / Node isolation' }
    if ($env:KRONO_SMOKE_SCOPE -in @('workspace-ui', 'runtime-workspaces')) {
        if (!(New-Object -ComObject WScript.Shell).AppActivate($script:process.Id)) { throw 'Could not activate the browser for pointer input' }
        $addressControl = Find 'BrowserAddress'
        $address = $addressControl.Current.BoundingRectangle
        $windowBounds = $script:window.Current.BoundingRectangle
        $pageX = [int]($address.Left + $address.Width / 2)
        # The fixture link covers the browser document below its heading.
        $pageY = [int](($address.Bottom + $windowBounds.Bottom) / 2)
        $deadline = (Get-Date).AddSeconds(5)
        $handle = $script:process.MainWindowHandle
        [KronoWindowCapture]::SetWindowPos($handle, [IntPtr](-1), 0, 0, 0, 0, 0x13) | Out-Null
        try {
            if ([KronoWindowCapture]::GetForegroundWindow() -ne $handle) { throw 'The browser lost foreground focus before the pointer test' }
            # Leave the link before re-entering it, even if the cursor was already over it at navigation.
            [KronoWindowCapture]::SetCursorPos($pageX, [int]$address.Top) | Out-Null
            Start-Sleep -Milliseconds 100
            if (![KronoWindowCapture]::SetCursorPos($pageX, $pageY)) { throw 'Could not move the pointer into the browser document' }
            [KronoWindowCapture]::mouse_event(1, 2, 2, 0, [UIntPtr]::Zero)
            do {
                $pointer = (Invoke-RestMethod ($Fixture + '/browser-pointer-proof')).browserPointerReached
                $destination = $addressControl.Current.ItemStatus
                if ($pointer -and $destination -like '*/fixture-destination') { break }
                Start-Sleep -Milliseconds 100
            } while ((Get-Date) -lt $deadline)
        } finally { [KronoWindowCapture]::SetWindowPos($handle, [IntPtr](-2), 0, 0, 0, 0, 0x13) | Out-Null }
        if (!$pointer -or $destination -notlike '*/fixture-destination') {
            Capture 'browser-pointer-window.png'
            if (!$pointer) { throw "The fixture did not receive the pointer on its browser link at screen point ($pageX, $pageY)" }
            throw 'The page received pointer input but the browser link destination was missing'
        }
        Capture 'native-browser-link-status.png'
        Invoke 'BrowserMoreOptions'
        Invoke 'BrowserMenuFind'
        SetValue 'BrowserFindInput' 'WebView2'
        PressEnterOn 'BrowserFindInput'
        $deadline = (Get-Date).AddSeconds(5)
        do {
            $selection = (Invoke-RestMethod ($Fixture + '/browser-selection')).browserSelection
            if ($selection -eq 'WebView2') { break }
            Start-Sleep -Milliseconds 100
        } while ((Get-Date) -lt $deadline)
        if ($selection -ne 'WebView2') { throw 'Enter in Find on page did not select the requested text' }
        Invoke 'Add bookmark' -ByName
        Invoke 'Save bookmark' -ByName
        Find 'Edit bookmark' -ByName | Out-Null
        Invoke 'BrowserMoreOptions'
        Invoke 'BrowserMenuClock'
        Find 'BrowserHistory' | Out-Null
        $buttons = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Button)
        $historyEntry = $script:window.FindAll([Windows.Automation.TreeScope]::Descendants, $buttons) |
            Where-Object { $_.Current.Name -match '^Native browser fixture, .*[0-9]' } | Select-Object -First 1
        if (!$historyEntry) { throw 'The history entry did not display its domain title and time' }
        Capture 'native-browser-history.png'
        Invoke 'WorkspaceAddTab'
        Find 'Search Google or enter an address' -ByName | Out-Null
        Start-Sleep -Milliseconds 600
        Capture 'native-browser-rounded-home.png'
    }
}
function TestGamePreviews {
    $names = 0..23 | ForEach-Object { (Find ('GameTile' + $_)).Current.Name }
    try {
        for ($index = 0; $index -lt $names.Count; $index++) {
            $tile = 'GameTile' + $index
            $card = FindOptional $tile
            if (!$card -or $card.Current.ItemStatus -ne 'Board preview available') {
                # Filtering brings lazy previews into view at any window width.
                SetValue 'GameSearch' $names[$index]
                $deadline = (Get-Date).AddSeconds(8)
                do {
                    $ready = (Find $tile).Current.ItemStatus -eq 'Board preview available'
                    if ($ready) { break }
                    Start-Sleep -Milliseconds 100
                } while ((Get-Date) -lt $deadline)
                if (!$ready) {
                    Capture 'native-game-preview-failure.png'
                    throw "The board preview for '$($names[$index])' did not render"
                }
            }
        }
    } finally {
        SetValue 'GameSearch' ''
    }
    (Find 'GameTile0').SetFocus()
}
function TestGameSaveLifecycle {
    SelectNav 'Games'
    TestGamePreviews
    $ticBounds = WaitForBounds 'GameTile1'
    $defaultWidth = $ticBounds.Width
    if ([Math]::Abs($ticBounds.Top - (WaitForBounds 'GameTile0').Top) -gt 2) { throw 'Adding a difficulty slider shifted a game card out of its row' }
    $sliders = $script:window.FindAll([Windows.Automation.TreeScope]::Descendants,
        (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, 'Bot difficulty')))
    $ranges = @($sliders | Where-Object { $_.Current.ControlType -eq [Windows.Automation.ControlType]::Slider })
    if ($ranges.Count -ne 5) { throw 'Five bot games did not expose independent difficulty sliders' }
    Toggle 'FavoriteGame1'
    Toggle 'GameFavoritesFilter'
    AssertGameCards @('GameTile1') 'favorites'
    if ([Math]::Abs((WaitForBounds 'GameTile1').Width - $defaultWidth) -gt 2) { throw 'A favorite card grew wider than the catalog cards' }
    Toggle 'GameFavoritesFilter'
    Toggle 'FavoriteGame1'
    Capture 'native-game-library-cards.png'
    OpenGameTile 0
    if ((Find 'GameStatus').Current.Name -like 'Paused*') { Invoke 'Pause / resume' -ByName }
    Invoke 'Move left' -ByName
    Invoke 'Restart' -ByName
    Invoke 'Move left' -ByName
    Invoke 'GameLibraryBack'
    $saved = (Invoke-RestMethod ($Fixture + '/game-proof')).saves | Where-Object game -eq 'Snake'
    if ($saved) { throw 'Entering, rejecting an invalid move or restarting an unplayed game created a save' }

    OpenGameTile 0
    if ((Find 'GameStatus').Current.Name -like 'Paused*') { Invoke 'Pause / resume' -ByName }
    Invoke 'Move right' -ByName
    $deadline = (Get-Date).AddSeconds(5)
    do {
        $played = ((Invoke-RestMethod ($Fixture + '/game-proof')).saves | Where-Object game -eq 'Snake').state
        if (!$played) { Start-Sleep -Milliseconds 100 }
    } while (!$played -and (Get-Date) -lt $deadline)
    if (!$played -or (!$played.Turned -and $played.Tick -le 0)) { throw 'A played round did not save progress' }
    if ((Find 'GameStatus').Current.Name -notlike 'Paused*') { Invoke 'Pause / resume' -ByName }
    Invoke 'GameLibraryBack'
    OpenGameTile 0 'New game' -RequireChoice
    Invoke 'GameLibraryBack'
    if ((Invoke-RestMethod ($Fixture + '/game-proof')).saves.game -contains 'Snake') { throw 'New game kept the previous save' }
    OpenGameTile 0
    Invoke 'Move right' -ByName
    $deadline = (Get-Date).AddSeconds(5)
    do {
        $saved = (Invoke-RestMethod ($Fixture + '/game-proof')).saves.game -contains 'Snake'
        if (!$saved) { Start-Sleep -Milliseconds 100 }
    } while (!$saved -and (Get-Date) -lt $deadline)
    if (!$saved) { throw 'A replacement save was not created after a move' }
    Invoke 'Restart' -ByName
    Invoke 'Move left' -ByName
    Invoke 'GameLibraryBack'
    $after = ((Invoke-RestMethod ($Fixture + '/game-proof')).saves | Where-Object game -eq 'Snake').state
    if ($after) { throw 'Restarting kept the previous save or created an untouched save' }
}
function ReopenTrayWorkspace([IntPtr]$Hwnd) {
    $relaunch = Start-Process -FilePath $Executable -WindowStyle Hidden -PassThru
    try {
        if (!$relaunch.WaitForExit(10000) -or $relaunch.ExitCode -ne 0) { throw 'Reopening Krono did not redirect to the running tray process' }
        $deadline = (Get-Date).AddSeconds(5)
        while (![KronoWindowCapture]::IsWindowVisible($Hwnd) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 100 }
        if (![KronoWindowCapture]::IsWindowVisible($Hwnd)) { throw 'The original tray window did not restore' }
    } finally { if (!$relaunch.HasExited) { Stop-Process -InputObject $relaunch } }
}
function TestAgentBrowser {
    UseFixtureModel
    SelectNav 'Chats'
    SelectChoice 'Mode' 'agent'
    SetValue 'Composer' 'NATIVE_BROWSER_PROOF'
    Invoke 'Send' -ByName
    Invoke 'Allow once' -ByName
    Find 'AgentBrowserTab' | Out-Null
    Invoke 'Allow once' -ByName
    WaitForRenderedReply 'Native agent browser verified.'
    $proof = Invoke-RestMethod ($Fixture + '/agent-browser-proof')
    if (!$proof.agentBrowserRan -or !$proof.profilesSeparate -or !$proof.agentCookiePresent) { throw 'Agent browser visit, link follow, or profile isolation failed' }
}
try {
    if ($env:KRONO_SMOKE_SCOPE -eq 'plugins-install-ui') {
        Add-Type -OutputAssembly (Join-Path $ReportDirectory 'gh.exe') -OutputType ConsoleApplication -TypeDefinition @'
using System;
using System.Threading;
public static class PluginFixture {
    public static int Main() {
        Console.WriteLine("one-time code KRNO-TEST");
        Thread.Sleep(15000);
        return 1;
    }
}
'@
        $env:PATH = "$ReportDirectory;$env:PATH"
    }
    Launch
    $windowPattern = $script:window.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern)
    if ($windowPattern.Current.WindowVisualState -ne [Windows.Automation.WindowVisualState]::Maximized) { throw 'Krono did not open maximized' }
    Find 'EmailInput' | Out-Null
    if ($env:KRONO_SMOKE_SCOPE -eq 'tooltip-input-ui') {
        function HoverAt($element) {
            if ([KronoWindowCapture]::GetForegroundWindow() -ne $script:process.MainWindowHandle) {
                throw 'Krono lost foreground before the pointer test'
            }
            $rect = $element.Current.BoundingRectangle
            if (![KronoWindowCapture]::SetCursorPos([int]($rect.Left + $rect.Width / 2), [int]($rect.Top + $rect.Height / 2))) {
                throw 'Could not move the mouse to the target'
            }
            [KronoWindowCapture]::mouse_event(1, 1, 0, 0, [UIntPtr]::Zero)
        }
        function CaptureInputPress($element, [string]$label) {
            HoverAt $element
            Capture "$label-rest.png" -Screen
            if ([KronoWindowCapture]::GetForegroundWindow() -ne $script:process.MainWindowHandle) {
                throw 'Krono lost foreground before the click test'
            }
            [KronoWindowCapture]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero)
            try { Capture "$label-pressed.png" -Screen } finally {
                [KronoWindowCapture]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
            }
        }
        if (!(New-Object -ComObject WScript.Shell).AppActivate($script:process.Id)) { throw 'Could not activate Krono to test input motion' }
        CaptureInputPress (Find 'EmailInput') 'email'
        CaptureInputPress (Find 'PasswordInput') 'password'
    }
    if ($env:KRONO_SMOKE_SCOPE -eq 'title-navigation-ui') {
        if (!(New-Object -ComObject WScript.Shell).AppActivate($script:process.Id)) { throw 'Could not activate Krono to test disabled title-bar arrows' }
        $email = WaitForBounds 'EmailInput'
        [KronoWindowCapture]::SetCursorPos([int]($email.Left + 10), [int]($email.Top + 10)) | Out-Null
        Capture 'native-title-navigation-disabled.png' -Screen
        foreach ($id in @('AppBack', 'AppForward')) {
            if ((Find $id).Current.IsEnabled) { throw "Expected $id to be disabled before signing in" }
            MoveToNavigationButton $id
            CaptureNavigationHover $id "native-$id-disabled-hover.png"
            if (![KronoWindowCapture]::ClickMouse(2, 4, 0)) { throw "Windows did not send a click to $id" }
            Find 'EmailInput' | Out-Null
        }
    }
    if ($env:KRONO_SMOKE_SCOPE -in @('workspace-ui', 'runtime-workspaces', 'games-lifecycle', 'tray-lifecycle', 'arcade-ui', 'attachment-ui', 'chat-activity-ui', 'stream-polish-ui', 'write-stop-ui', 'error-detail-ui', 'delete-chat-ui', 'navigation-timing-ui', 'menus-ui', 'settings-ui', 'visual-ui', 'navigation-ui', 'title-navigation-ui', 'mixed-model-ui', 'models-focus-scroll-ui', 'tooltip-input-ui', 'dropdown-ui', 'plugins-ui', 'local-model-ui', 'model-recovery-ui', 'markdown-ui', 'browser-feedback', 'plugins-layout', 'plugins-install-ui', 'appearance-layout', 'dropdown-empty-ui', 'desktop-notices', 'project-list-ui', 'project-draft-ui')) {
        SetValue 'EmailInput' 'native-fixture@example.com'
        SetValue 'PasswordInput' 'fixture-password'
        Invoke 'LoginButton'
        Find 'Sign out' -ByName | Out-Null
        if ($env:KRONO_SMOKE_SCOPE -eq 'navigation-timing-ui') {
            WaitForBounds 'Composer' | Out-Null
            $closeClock = [Diagnostics.Stopwatch]::StartNew()
            if (!$script:process.CloseMainWindow()) { throw 'Could not request fixture close' }
            if (!$script:process.WaitForExit(5000)) { throw 'Responsive close did not exit' }
            $closeClock.Stop()
            if ($script:process.ExitCode -ne 0) { throw ("Fixture close crashed after {0} ms with code 0x{1:X8}" -f $closeClock.ElapsedMilliseconds, $script:process.ExitCode) }
            $startupClock = [Diagnostics.Stopwatch]::StartNew()
            Launch
            Find 'Composer' | Out-Null
            $startupClock.Stop()
            $samplesTask = [KronoWindowCapture]::ObserveUiLatency($script:process.MainWindowHandle)
            $path = foreach ($entry in @(@('Settings', 'SettingsCategories'), @('Scheduled tasks', 'ScheduleEnabled'), @('Chats', 'Composer'))) {
                $element = Find $entry[0] -ByName
                @{ selector = $element.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern); target = $entry[1] }
            }
            $switches = [Diagnostics.Stopwatch]::StartNew()
            for ($repeat = 0; $repeat -lt 8; $repeat++) {
                foreach ($section in $path) {
                    $section.selector.Select()
                    Find $section.target | Out-Null
                }
            }
            $switches.Stop()
            $samples = @($samplesTask.GetAwaiter().GetResult() | Sort-Object)
            $p95 = $samples[[Math]::Min($samples.Count - 1, [int][Math]::Floor($samples.Count * 0.95))]
            Write-Output ("NATIVE_TIMING startup-ms={0} close-ms={1} navigation-24-ms={2} ui-p95-ms={3:F1} ui-max-ms={4:F1} samples={5}" -f
                $startupClock.ElapsedMilliseconds, $closeClock.ElapsedMilliseconds, $switches.ElapsedMilliseconds, $p95, $samples[-1], $samples.Count)
            return
        }
        if ($env:KRONO_SMOKE_SCOPE -eq 'delete-chat-ui') {
            Invoke-RestMethod -Method Post ($Fixture + '/seed-delete-chat') | Out-Null
            SelectNav 'Settings'
            SelectSettingsCategory 'Appearance'
            SelectChoice 'Appearance' 'dark'
            $symbols = (Find 'BackgroundSymbols').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
            if ($symbols.Current.ToggleState -ne 'On') { throw 'Symbols should default to on' }
            $symbols.Toggle()
            Start-Sleep -Milliseconds 300
            Capture 'native-symbols-off.png'
            $symbols.Toggle()
            SelectNav 'Chats'
            Find 'Chat deletion fixture' -ByName | Out-Null
            Invoke '+ New chat' -ByName
            SetValue 'Composer' 'unsent new chat'
            function SelectFixtureChat {
                $entry = Find 'Chat deletion fixture' -ByName
                $pattern = $null
                while ($entry -and !$entry.TryGetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern, [ref]$pattern)) {
                    $entry = [Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($entry)
                }
                $pattern.Select()
                Start-Sleep -Milliseconds 250
            }
            function CheckDraft([string]$Expected) {
                $value = (Find 'Composer').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
                if ($value -cne $Expected) { throw 'Incorrect conversation draft' }
            }
            SelectFixtureChat
            CheckDraft ''
            SetValue 'Composer' 'unsent existing chat'
            Invoke '+ New chat' -ByName
            CheckDraft 'unsent new chat'
            SelectFixtureChat
            CheckDraft 'unsent existing chat'
            OpenSideChatFromMenu
            SetValue 'SideComposer' 'unsent side chat'
            Start-Sleep -Milliseconds 350
            Invoke 'AddSideTab'
            Invoke 'Files' -ByName
            Find 'SideTab-Files' | Out-Null
            Capture 'native-shared-tabs.png'
            $target = (Find 'AddSideTab').Current.BoundingRectangle
            $handle = $script:process.MainWindowHandle
            [KronoWindowCapture]::SetWindowPos($handle, [IntPtr](-1), 0, 0, 0, 0, 0x13) | Out-Null
            try {
                [KronoWindowCapture]::SetPhysicalCursorPos([int]($target.Left + $target.Width/2), [int]($target.Top + $target.Height/2)) | Out-Null
                Start-Sleep -Milliseconds 100
                [KronoWindowCapture]::MouseStep(1, 0, 1) | Out-Null
                Start-Sleep -Milliseconds 180
                Capture 'native-side-hover.png'
                if (![KronoWindowCapture]::IsHand()) { throw 'Expected a hand over Add side tab' }
            } finally { [KronoWindowCapture]::SetWindowPos($handle, [IntPtr](-2), 0, 0, 0, 0, 0x13) | Out-Null }
            foreach ($kind in @('Browser','Terminal')) {
                Start-Sleep -Milliseconds 300
                Invoke 'AddSideTab'
                $condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $kind)
                $deadline = (Get-Date).AddSeconds(5)
                do {
                    $entry = $script:window.FindAll([Windows.Automation.TreeScope]::Descendants, $condition) |
                        Where-Object { $_.Current.ClassName -like '*MenuFlyoutItem' } | Select-Object -First 1
                } while (!$entry -and (Get-Date) -lt $deadline)
                $entry.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
                Find ('SideTab-' + $kind) | Out-Null
            }
            Start-Sleep -Milliseconds 400
            Capture 'native-all-side-tabs.png'
            (Find 'SideTab-Side chat').GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
            $sideValue = (Find 'SideComposer').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
            if ($sideValue -ne 'unsent side chat') { throw 'Side tab lost its draft' }
            Invoke 'Close side chat' -ByName
            Start-Sleep -Milliseconds 300
            $actions = (Find 'ChatList').FindFirst([Windows.Automation.TreeScope]::Descendants,
                [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, 'Chat actions'))
            $actions.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            $deleteItem = Find 'Delete chat' -ByName
            $deleteBounds = $deleteItem.Current.BoundingRectangle
            $windowHandle = $script:process.MainWindowHandle
            [KronoWindowCapture]::SetWindowPos($windowHandle, [IntPtr](-1), 0, 0, 0, 0, 0x13) | Out-Null
            try {
                [KronoWindowCapture]::SetPhysicalCursorPos([int]($deleteBounds.Left + 40), [int]($deleteBounds.Top + $deleteBounds.Height / 2)) | Out-Null
                [KronoWindowCapture]::MouseStep(1, 0, 1) | Out-Null
                Start-Sleep -Milliseconds 160
                Capture 'native-delete-menu-hover.png' -Screen
            } finally { [KronoWindowCapture]::SetWindowPos($windowHandle, [IntPtr](-2), 0, 0, 0, 0, 0x13) | Out-Null }
            Invoke 'Delete chat' -ByName
            Find 'Delete this chat?' -ByName | Out-Null
            Capture 'native-dark-delete-dialog.png'
            Invoke 'Cancel' -ByName
            Start-Sleep -Milliseconds 400
            Find 'Chat deletion fixture' -ByName | Out-Null
            $actions = (Find 'ChatList').FindFirst([Windows.Automation.TreeScope]::Descendants,
                [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, 'Chat actions'))
            $actions.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            Invoke 'Delete chat' -ByName
            Find 'Delete this chat?' -ByName | Out-Null
            Invoke 'Delete chat' -ByName
            SelectNav 'Settings'
            SelectNav 'Chats'
            $condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, 'Chat deletion fixture')
            if ($script:window.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)) { throw 'Deleted chat returned after reloading' }
            $archiveName = 'Archived chat fixture with its complete long name in the archive'
            $archived = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $archiveName)
            if ($script:window.FindFirst([Windows.Automation.TreeScope]::Descendants, $archived)) { throw 'An archived chat appeared in the regular rail' }
            SelectNav 'Settings'
            SelectSettingsCategory 'Conversations'
            Invoke 'OpenArchivedChats'
            Find 'ArchivedChatsHeading' | Out-Null
            Find 'Archive test project' -ByName | Out-Null
            $emptyProject = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, 'Project without archived chats')
            if ($script:window.FindFirst([Windows.Automation.TreeScope]::Descendants, $emptyProject)) { throw 'Archive showed a project with no archived chats' }
            $archivedRow = Find 'ArchivedChat-archive-proof'
            if ($archivedRow.Current.Name -ne $archiveName) { throw 'Archive did not show the full chat name' }
            Find 'SettingsCategories' | Out-Null
            Capture 'native-archive-projects.png'
            $preview = $archivedRow.FindFirst([Windows.Automation.TreeScope]::Descendants,
                [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, 'Preview'))
            $preview.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            Find 'Back to archived chats' -ByName | Out-Null
            if (FindOptional 'Composer') { throw 'Archived preview exposed an editor' }
            Invoke 'Back to archived chats' -ByName
            $archivedRow = Find 'ArchivedChat-archive-proof'
            $restore = $archivedRow.FindFirst([Windows.Automation.TreeScope]::Descendants,
                [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, 'Restore'))
            $restore.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            Find 'Expired archive fixture' -ByName | Out-Null
            Invoke 'Back to Conversations' -ByName
            SelectChoice 'ArchiveRetention' 'After 30 days'
            $proof = Invoke-RestMethod ($Fixture + '/archive-proof')
            if (!(($proof | Where-Object id -eq 'archive-expired').deleted_at)) { throw 'The old archived chat did not expire by its archive time' }
            if (($proof | Where-Object id -eq 'archive-proof').archived -ne 0 -or ($proof | Where-Object id -eq 'archive-proof').deleted_at) {
                throw 'Restoring a chat did not remove it from retention'
            }
            CloseApp
            Launch
            Find 'A title recovered from this first message' -ByName | Out-Null
            SelectNav 'Settings'
            SelectSettingsCategory 'Diagnostics'
            $logWidth = (WaitForBounds 'DiagnosticLogContents').Width
            $pageWidth = (WaitForBounds 'DiagnosticsPageScroll').Width
            if ($logWidth -lt $pageWidth * 0.90) { throw "Diagnostic log width $logWidth is too small for a $pageWidth viewport" }
            SelectNav 'Chats'
            WaitForBounds 'Composer' | Out-Null
            if ((Find 'ContextRailScroll').Current.ItemStatus -ne 'Open') { throw 'Chats did not keep its sidebar open after navigation' }
            SelectNav 'Scheduled tasks'
            Find '+ New task' -ByName | Out-Null
            if ((Find 'ContextRailScroll').Current.ItemStatus -ne 'Open') { throw 'Scheduled tasks did not keep its sidebar open after navigation' }
            Write-Output 'NATIVE_SMOKE_PASS: grouped archive, expiry, name recovery, full-width logs and sidebar navigation'
            return
        }
        if ($env:KRONO_SMOKE_SCOPE -eq 'error-detail-ui') {
            SelectNav 'Settings'
            SelectSettingsCategory 'Appearance'
            SelectChoice 'Appearance' 'halloween'
            SelectSettingsCategory 'Models'
            SelectChoice 'Provider' 'OpenAI'
            SetValue 'ProviderKey' 'fixture-provider-key'
            Invoke 'Save key' -ByName
            Find 'gpt-native-fixture-model' -ByName | Out-Null
            SelectConfiguredModel 'gpt-native-fixture-model'
            SelectChoice 'Mode' 'agent'
            SetValue 'Composer' 'NATIVE_DETAILED_FAILURE_PROOF'
            Invoke 'Send' -ByName
            $reason = 'The fixture model cannot allocate memory for the requested batch.'
            $message = Find 'ErrorMessage'
            if (!$message.Current.Name.Contains($reason) -or $message.Current.Name -match 'Run ID|Diagnostics') {
                throw 'The provider error did not appear directly in the notification'
            }
            $copy = WaitForBounds 'CopyError'
            $bounds = $message.Current.BoundingRectangle
            if ($copy.Bottom -ge $bounds.Top) { throw 'Error actions still share a row with the error text' }
            Find 'CompletedResponseBody' | Out-Null
            $code = Find 'MarkdownCodeBox'
            $literal = "const raw = a === b && c !== d;`n// **literal** [link](sample) <value> => &amp;"
            $codeText = $code.GetCurrentPattern([Windows.Automation.TextPattern]::Pattern).DocumentRange.GetText(-1)
            if ($codeText.Replace("`r", '').Trim() -cne $literal) { throw 'The code box did not preserve literal text' }
            Capture 'native-error-notice.png'
            $log = Get-Content (Join-Path $ReportDirectory 'agent-activity.log') -Raw
            if (!$log.Contains($reason)) { throw 'The specific failure was missing from Diagnostics' }
            Add-Type -AssemblyName System.Windows.Forms
            $previous = [Windows.Forms.Clipboard]::GetDataObject()
            try {
                Invoke 'CopyError'
                $deadline = (Get-Date).AddSeconds(3)
                do { $copied = Get-Clipboard -Raw; if ($copied -like "*$reason*") { break }; Start-Sleep -Milliseconds 80 } while ((Get-Date) -lt $deadline)
                if ($copied -notlike "*$reason*") { throw 'Copy error omitted the underlying failure' }
                Invoke 'Copy code' -ByName
                $deadline = (Get-Date).AddSeconds(3)
                do {
                    $copiedCode = Get-Clipboard -Raw
                    if ($copiedCode -and $copiedCode.Replace("`r", '').TrimEnd("`n") -ceq $literal) { break }
                    Start-Sleep -Milliseconds 80
                } while ((Get-Date) -lt $deadline)
                if (!$copiedCode -or $copiedCode.Replace("`r", '').TrimEnd("`n") -cne $literal) { throw 'Copy code changed the raw code' }
            } finally {
                if ($previous) { [Windows.Forms.Clipboard]::SetDataObject($previous, $true) }
                else { [Windows.Forms.Clipboard]::Clear() }
            }
            Write-Output 'NATIVE_SMOKE_PASS: Halloween error card layout, diagnostic details, and literal code display and clipboard'
            return
        }
        if ($env:KRONO_SMOKE_SCOPE -eq 'write-stop-ui') {
            SelectNav 'Settings'
            SelectSettingsCategory 'Models'
            SelectChoice 'Provider' 'OpenAI'
            SetValue 'ProviderKey' 'fixture-provider-key'
            Invoke 'Save key' -ByName
            Find 'gpt-native-fixture-model' -ByName | Out-Null
            SelectConfiguredModel 'gpt-native-fixture-model'
            SelectChoice 'Mode' 'agent'
            SelectChoice 'Permissions' 'ask'
            SetValue 'Composer' 'NATIVE_DIRECT_WRITE'
            Invoke 'Send' -ByName
            Invoke 'Allow once' -ByName
            WaitForRenderedReply 'The replacement was written.'
            $written = Join-Path $ReportDirectory 'native-write-proof.txt'
            if ((Get-Content -LiteralPath $written -Raw) -ne 'replacement') { throw 'The approved write did not replace the file' }
            SetValue 'Composer' 'NATIVE_PARENT_WAIT'
            Invoke 'Send' -ByName
            $deadline = (Get-Date).AddSeconds(8)
            do { $running = (Invoke-RestMethod ($Fixture + '/side-proof')).parentHeld; if (!$running) { Start-Sleep -Milliseconds 80 } } while (!$running -and (Get-Date) -lt $deadline)
            if (!$running) { throw 'The cancellation fixture was not running' }
            $stopCondition = [Windows.Automation.AndCondition]::new(
                [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, 'Stop'),
                [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Button))
            $stop = $script:window.FindFirst([Windows.Automation.TreeScope]::Descendants, $stopCondition)
            if (!$stop) { throw 'The running chat had no Stop button' }
            $stop.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            WaitForRenderedReply 'Stopped by you.'
            if (FindOptional 'ErrorNotice') { throw 'Manual stop displayed an error notice' }
            Write-Output 'NATIVE_SMOKE_PASS: direct file replacement with approval and manual stop without an error'
            return
        }
        if ($env:KRONO_SMOKE_SCOPE -eq 'stream-polish-ui') {
            SelectNav 'Settings'
            SelectSettingsCategory 'Models'
            SelectChoice 'Provider' 'OpenAI'
            SetValue 'ProviderKey' 'fixture-provider-key'
            Invoke 'Save key' -ByName
            Find 'gpt-native-fixture-model' -ByName | Out-Null
            SelectConfiguredModel 'gpt-native-fixture-model'
            SelectNav 'Chats'
            SelectChoice 'Mode' 'agent'
            SelectChoice 'Permissions' 'ask'
            SetValue 'Composer' 'NATIVE_ACTIVITY_PROOF'
            Invoke 'Send' -ByName
            Find 'LiveThinking' | Out-Null
            Find 'In progress' -ByName | Out-Null
            if (FindOptional 'LiveThinking') { throw 'The thinking indicator stayed visible during tool execution' }
            $messageBounds = WaitForBounds 'ApprovalMessage'
            $buttons = @('Review details', 'Deny', 'Allow once') | ForEach-Object { (Find $_ -ByName).Current.BoundingRectangle }
            $rowCenter = ($buttons[0].Left + $buttons[2].Right) / 2
            $noticeCenter = ($messageBounds.Left + $messageBounds.Right) / 2
            if ([Math]::Abs($rowCenter - $noticeCenter) -gt 2 -or $buttons[0].Top -ne $buttons[2].Top -or
                $buttons[0].Height -ne $buttons[2].Height -or $buttons[0].Top -lt $messageBounds.Bottom) {
                throw 'The approval buttons are not centered together below the message'
            }
            Invoke 'Allow once' -ByName
            Find 'LiveThinking' | Out-Null
            WaitForRenderedReply 'Internal drafting recap.'
            if (FindOptional 'LiveThinking') { throw 'The thinking indicator stayed visible during streamed progress' }
            $section = Find 'LiveWorkDetails'
            $expand = $section.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
            if ($expand.Current.ExpandCollapseState -ne [Windows.Automation.ExpandCollapseState]::Expanded) { throw 'Progress text closed the workflow' }
            $streamCondition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, 'StreamingMarkdownBlock')
            if (!$section.FindFirst([Windows.Automation.TreeScope]::Descendants, $streamCondition)) { throw 'Progress text was rendered outside workflow' }
            Invoke-RestMethod -Method Post ($Fixture + '/start-activity-answer') | Out-Null
            WaitForRenderedReply 'Activity fixture completed.'
            $work = (Find 'LiveWorkDetails').GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
            if ($work.Current.ExpandCollapseState -ne [Windows.Automation.ExpandCollapseState]::Collapsed) {
                throw 'Work did not collapse when the answer started'
            }
            Invoke-RestMethod -Method Post ($Fixture + '/finish-activity-answer') | Out-Null
            $final = (Find 'CompletedResponseBody').GetCurrentPattern([Windows.Automation.TextPattern]::Pattern).DocumentRange.GetText(-1)
            if ($final.Trim() -ne 'Activity fixture completed.') { throw 'The final answer included work narration' }
            Find 'CompletedFileChanges' | Out-Null
            TestStreamingLayout 'NATIVE_SCROLL_LAYOUT_PROOF'
            Invoke '+ New chat' -ByName
            SetValue 'Composer' 'Please fix calculator buttons'
            Invoke 'Send' -ByName
            $unmarkedAnswer = (Find 'CompletedResponseBody').GetCurrentPattern([Windows.Automation.TextPattern]::Pattern).DocumentRange.GetText(-1)
            if ($unmarkedAnswer.Trim() -ne 'The calculator buttons have been repaired.') { throw 'Unmarked terminal text was not saved as the answer' }
            Find 'Fix calculator buttons' -ByName | Out-Null
            Write-Output 'NATIVE_SMOKE_PASS: centered approval, live work collapse, clean final answer, stable Markdown streaming and separate scroll shortcut'
            return
        }
        if ($env:KRONO_SMOKE_SCOPE -eq 'chat-activity-ui') {
            SelectNav 'Settings'
            SelectSettingsCategory 'Notifications'
            SelectChoice 'AgentAttentionSound' 'Default'
            SelectChoice 'AgentCompletionSound' 'Custom file'
            Find 'Choose sound file for Agent finishes' -ByName | Out-Null
            if ((Find 'Preview Agent finishes' -ByName).Current.IsEnabled) { throw 'Custom sound preview was enabled without a file' }
            SelectChoice 'AgentCompletionSound' 'Default'
            Find 'Preview Agent finishes' -ByName | Out-Null
            SelectSettingsCategory 'Models'
            SelectChoice 'Provider' 'OpenAI'
            SetValue 'ProviderKey' 'fixture-provider-key'
            Invoke 'Save key' -ByName
            Find 'gpt-native-fixture-model' -ByName | Out-Null
            SelectConfiguredModel 'gpt-native-fixture-model'
            SelectNav 'Chats'
            SelectChoice 'Mode' 'agent'
            if (FindOptional 'ToolsWorkspaceLauncher') { throw 'Tools launcher appeared before the first message' }
            SetValue 'Composer' 'NATIVE_ACTIVITY_PROOF'
            SelectNav 'Settings'
            SelectSettingsCategory 'Appearance'
            $preview = (Find 'LiveMarkdownEditing').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
            if ($preview.Current.ToggleState -eq [Windows.Automation.ToggleState]::Off) { $preview.Toggle() }
            SelectNav 'Chats'
            $shell = New-Object -ComObject WScript.Shell
            if (!$shell.AppActivate($script:process.Id)) { throw 'Could not activate the composer for the keyboard check' }
            $editor = Find 'Composer'
            $bounds = WaitForBounds 'Composer'
            [KronoWindowCapture]::SetCursorPos([int]($bounds.Left + $bounds.Width / 2), [int]($bounds.Top + $bounds.Height / 2)) | Out-Null
            [KronoWindowCapture]::ClickMouse(2, 4, 0) | Out-Null
            $draftText = $editor.GetCurrentPattern([Windows.Automation.TextPattern]::Pattern)
            $draftText.DocumentRange.Select()
            [KronoWindowCapture]::TypeText('abcd') | Out-Null
            $shell.SendKeys('+{ENTER}')
            [KronoWindowCapture]::TypeText('1234') | Out-Null
            Start-Sleep -Milliseconds 200
            [KronoWindowCapture]::PressControlKey(0x24) | Out-Null
            [KronoWindowCapture]::PressExtendedKey(0x27) | Out-Null
            [KronoWindowCapture]::PressExtendedKey(0x27) | Out-Null
            [KronoWindowCapture]::PressExtendedKey(0x26) | Out-Null
            [KronoWindowCapture]::TypeText('x') | Out-Null
            [KronoWindowCapture]::PressExtendedKey(0x28) | Out-Null
            [KronoWindowCapture]::PressExtendedKey(0x28) | Out-Null
            [KronoWindowCapture]::TypeText('y') | Out-Null
            Start-Sleep -Milliseconds 250
            $draft = $draftText.DocumentRange.GetText(-1)
            if (($draft -replace '\r\n?', "`n").TrimEnd() -ne "xabcd`n1234y") {
                $sample = $draft -replace '[^abcd1234xy\r\n]', '.' -replace '[\r\n]', '|'
                throw "Vertical caret movement did not respect the first and last line boundaries ($sample)"
            }
            $draftText.DocumentRange.Select()
            [KronoWindowCapture]::TypeText('NATIVE_ACTIVITY_PROOF') | Out-Null
            Start-Sleep -Milliseconds 350
            if ($draftText.DocumentRange.GetText(-1).Trim() -ne 'NATIVE_ACTIVITY_PROOF') { throw 'The keyboard fixture did not reset the draft before sending' }
            Invoke 'Send' -ByName
            Find 'ToolCall-native-activity-write' | Out-Null
            Find 'In progress' -ByName | Out-Null
            if (FindOptional 'Allow once' -ByName) { throw 'The call did not appear before its streamed arguments completed' }
            Find 'Reasoning before the fixture write.' -ByName | Out-Null
            Find 'Allow once' -ByName | Out-Null
            $editor = Find 'Composer'
            if ($editor.GetCurrentPattern([Windows.Automation.TextPattern]::Pattern).DocumentRange.GetText(-1).Trim().Length -ne 0) {
                throw 'Sending did not clear the live Markdown composer'
            }
            $liveOrder = @($script:window.FindAll([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.Condition]::TrueCondition) |
                ForEach-Object { $_.Current.AutomationId } | Where-Object { $_ -in @('ModelReasoningBlock','RunNarration','ToolCall-native-activity-write') })
            if (($liveOrder -join ',') -ne 'ModelReasoningBlock,RunNarration,ToolCall-native-activity-write') { throw "The live transcript was out of order: $liveOrder" }
            $streamed = (Find 'RunNarration').GetCurrentPattern([Windows.Automation.TextPattern]::Pattern).DocumentRange.GetText(-1)
            if ($streamed -notmatch 'Streaming activity heading' -or $streamed -match '##') { throw 'The live response did not render Markdown' }
            WaitForBounds 'MarkdownCallout' | Out-Null
            Find 'MarkdownCodeBox' | Out-Null
            $elapsed = Find 'LiveWorkTime'
            $initial = $elapsed.Current.Name
            $deadline = (Get-Date).AddSeconds(3)
            while ($elapsed.Current.Name -eq $initial -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 100 }
            if ($elapsed.Current.Name -eq $initial) { throw 'The live work clock did not advance' }
            $approvalButtonCenters = foreach ($label in 'Review details', 'Deny', 'Allow once') {
                $bounds = (Find $label -ByName).Current.BoundingRectangle
                $bounds.Top + $bounds.Height / 2
            }
            if (($approvalButtonCenters | Measure-Object -Maximum).Maximum - ($approvalButtonCenters | Measure-Object -Minimum).Minimum -gt 1) {
                throw 'Approval buttons do not share a vertical center'
            }
            Invoke '+ New chat' -ByName
            if (FindOptional 'Open chat' -ByName) { throw 'A run banner was shown over another chat' }
            $allowName = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, 'Allow once')
            if ($script:window.FindFirst([Windows.Automation.TreeScope]::Descendants, $allowName)) {
                throw 'An approval is visible in a different chat'
            }
            Start-Sleep -Milliseconds 5200
            $working = Find 'Agent working' -ByName
            $walker = [Windows.Automation.TreeWalker]::ControlViewWalker
            while ($working -and $working.Current.ControlType -ne [Windows.Automation.ControlType]::ListItem) {
                $working = $walker.GetParent($working)
            }
            if (!$working) { throw 'The working chat was not found in the sidebar' }
            $working.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
            Find 'Allow once' -ByName | Out-Null
            Invoke 'Allow once' -ByName
            $deadline = (Get-Date).AddSeconds(3)
            do {
                $changes = FindOptional 'LiveFileChanges'
                if ($changes.Current.Name -match '1\s+\+2') { break }
                Start-Sleep -Milliseconds 50
            } while ((Get-Date) -lt $deadline)
            if ($changes.Current.Name -notmatch '1\s+\+2') { throw 'Live file counts did not update during the run' }
            WaitForRenderedReply 'Internal drafting recap.'
            $section = Find 'LiveWorkDetails'
            $expand = $section.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
            if ($expand.Current.ExpandCollapseState -ne [Windows.Automation.ExpandCollapseState]::Expanded) { throw 'Progress text closed the workflow' }
            $streamCondition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, 'StreamingMarkdownBlock')
            if (!$section.FindFirst([Windows.Automation.TreeScope]::Descendants, $streamCondition)) { throw 'Progress text was rendered outside workflow' }
            Invoke-RestMethod -Method Post ($Fixture + '/start-activity-answer') | Out-Null
            WaitForRenderedReply 'Activity fixture completed.'
            $liveWork = (Find 'LiveWorkDetails').GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
            if ($liveWork.Current.ExpandCollapseState -ne [Windows.Automation.ExpandCollapseState]::Collapsed) {
                throw 'Work did not collapse when the answer started'
            }
            Invoke-RestMethod -Method Post ($Fixture + '/finish-activity-answer') | Out-Null
            $completed = (Find 'CompletedResponseBody').GetCurrentPattern([Windows.Automation.TextPattern]::Pattern).DocumentRange.GetText(-1)
            if ($completed.Trim() -ne 'Activity fixture completed.') { throw 'The completed response included drafting or omitted the final answer' }
            $work = (Find 'Work details' -ByName).GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
            if ($work.Current.ExpandCollapseState -ne [Windows.Automation.ExpandCollapseState]::Collapsed) { throw 'Completed work did not collapse' }
            $work.Expand()
            $narration = (Find 'RunNarration').GetCurrentPattern([Windows.Automation.TextPattern]::Pattern).DocumentRange.GetText(-1)
            if (!$narration.Contains(([char]0x2022 + ' Bullet item')) -or !$narration.Contains('4. First numbered item') -or !$narration.Contains('5. Second numbered item')) {
                throw 'Markdown did not distinguish bullets from ordered list numbering'
            }
            $callout = Find 'MarkdownCallout'
            $codeBox = Find 'MarkdownCodeBox'
            Find 'Copy callout' -ByName | Out-Null
            Find 'Copy code' -ByName | Out-Null
            function ReadMarkdownBox($box) {
                $textPattern = $null
                if ($box.TryGetCurrentPattern([Windows.Automation.TextPattern]::Pattern, [ref]$textPattern)) {
                    return $textPattern.DocumentRange.GetText(-1)
                }
                return ($box.FindAll([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.Condition]::TrueCondition) |
                    ForEach-Object { $_.Current.Name }) -join ' '
            }
            if ($callout.Current.Name -ne 'Note' -or $codeBox.Current.Name -ne 'js' -or
                (ReadMarkdownBox $callout) -notlike '*Code for this check.*' -or (ReadMarkdownBox $codeBox) -notlike '*const checked = true;*') {
                throw 'The assistant callout or code box did not render its content'
            }
            if ((Find 'ResponseModel').Current.Name -ne 'gpt-native-fixture-model') { throw 'The completed response did not show its model' }
            Find ('Changed files ' + [char]0x00B7 + ' 1   +2 ' + [char]0x2212 + '1') -ByName | Out-Null
            $activityIds = @($script:window.FindAll([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.Condition]::TrueCondition) |
                ForEach-Object { $_.Current.AutomationId } | Where-Object { $_ -in @('ModelReasoningBlock','ToolCall-native-activity-write') })
            if (($activityIds -join ',') -ne 'ModelReasoningBlock,ToolCall-native-activity-write,ModelReasoningBlock') {
                throw "Reasoning and tool calls were out of order: $activityIds"
            }
            $reasoningId = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, 'ModelReasoningBlock')
            foreach ($reasoning in $script:window.FindAll([Windows.Automation.TreeScope]::Descendants, $reasoningId)) {
                $reasoning.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
            }
            Find 'Reasoning before the fixture write.' -ByName | Out-Null
            Find 'Reasoning after the fixture write.' -ByName | Out-Null
            $call = (Find 'ToolCall-native-activity-write').GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
            if ($call.Current.ExpandCollapseState -ne [Windows.Automation.ExpandCollapseState]::Collapsed) { throw 'Tool call opened by default' }
            $call.Expand()
            $raw = (Find 'ToolInput-native-activity-write').Current.Name
            $input = ConvertFrom-Json $raw
            if ($input.path -ne (Join-Path $ReportDirectory 'activity-proof.txt') -or $input.content -ne "first line`nsecond line`n") {
                throw 'Tool input did not contain the original JSON arguments'
            }
            $work.Collapse()
            $marks = [Windows.Automation.PropertyCondition]::new(
                [Windows.Automation.AutomationElement]::AutomationIdProperty, 'ConversationMapMarker')
            if ($script:window.FindAll([Windows.Automation.TreeScope]::Descendants, $marks).Count -ne 1) { throw 'Conversation map included a response' }
            $windowPattern.SetWindowVisualState([Windows.Automation.WindowVisualState]::Normal)
            if (![KronoWindowCapture]::SetWindowPos($script:process.MainWindowHandle, [IntPtr]::Zero, 35, 35, 960, 700, 0x14)) {
                throw 'Could not set the fixture window to a narrow layout'
            }
            Start-Sleep -Milliseconds 250
            $composerBounds = WaitForBounds 'Composer'
            $launcherBounds = WaitForBounds 'ToolsWorkspaceLauncher'
            $windowBounds = $script:window.Current.BoundingRectangle
            if ([Math]::Abs($launcherBounds.Right - $composerBounds.Right) -gt 9 -or
                $launcherBounds.Top -gt $windowBounds.Top + $windowBounds.Height / 3) {
                throw 'Tools launcher is not in the upper-right corner of the chat'
            }
            if (FindOptional 'OpenSideChatButton') { throw 'Side chat still occupies the composer toolbar' }
            foreach ($id in @('Mode', 'Permissions', 'ChatProjectButton', 'ComposerModelButton')) {
                $controlBounds = WaitForBounds $id
                if ($controlBounds.Left -lt $composerBounds.Left - 2 -or $controlBounds.Right -gt $composerBounds.Right + 2) {
                    throw "$id overflowed the narrow composer"
                }
            }
            Invoke 'ToolsWorkspaceLauncher'
            Invoke 'Files' -ByName
            if ((Find 'FileChangeCounts').Current.Name -ne ('+2 ' + [char]0x2212 + '1')) { throw 'The sidebar did not show both file change counters' }
            Invoke 'activity-proof.txt' -ByName
            WaitForBounds 'SideFilePreview' | Out-Null
            $diff = (Find 'FilePreviewText').Current.Name
            if ($diff -notmatch ('^ {3}' + [char]0x2212 + ' old line\s+1 {2}\+ first line\s+2 {2}\+ second line')) {
                throw 'The diff did not leave an aligned, blank gutter for the removed line'
            }
            if (!$shell.AppActivate($script:process.Id)) { throw 'Could not activate the file split test' }
            Start-Sleep -Milliseconds 400
            $split = WaitForBounds 'FilePaneDivider'
            $x = [int]($split.Left + $split.Width / 2)
            $y = [int]($split.Top + $split.Height / 2)
            [KronoWindowCapture]::SetPhysicalCursorPos($x, $y) | Out-Null
            Start-Sleep -Milliseconds 100
            if (![KronoWindowCapture]::MouseStep(2, 0)) { throw 'Could not press the file divider' }
            try {
                Start-Sleep -Milliseconds 120
                for ($step = 0; $step -lt 4; $step++) {
                    if (![KronoWindowCapture]::MouseStep(1, 12)) { throw 'Could not move the divider pointer' }
                    Start-Sleep -Milliseconds 40
                }
            } finally { [KronoWindowCapture]::MouseStep(4, 0) | Out-Null }
            Start-Sleep -Milliseconds 200
            $moved = (WaitForBounds 'FilePaneDivider').Top
            if ($moved -le $split.Top + 15) {
                Capture 'file-pane-drag-failure.png' -Screen
                throw "Dragging did not resize the file tree ($($split.Top) to $moved)"
            }
            if ($env:KRONO_SMOKE_CAPTURE_DESKTOP -eq '1') { Capture 'native-file-diff.png' -Screen }
            Invoke 'ToggleFileTree'
            Find 'Show file tree' -ByName | Out-Null
            Start-Sleep -Milliseconds 300
            if ((FindOptional 'FilePaneDivider').Current.BoundingRectangle.Height -gt 0) { throw 'The divider remained visible after the tree collapsed' }
            WaitForBounds 'SideFilePreview' | Out-Null
            Invoke 'ToggleFileTree'
            WaitForBounds 'FilePaneDivider' | Out-Null
            Invoke 'activity-proof.txt' -ByName
            if ((FindOptional 'SideFilePreview').Current.BoundingRectangle.Height -gt 0) { throw 'Selecting the same file again did not hide its preview' }
            Invoke 'activity-proof.txt' -ByName
            WaitForBounds 'SideFilePreview' | Out-Null
            Invoke '+ New chat' -ByName
            Find 'What would you like to work on?' -ByName | Out-Null
            if (FindOptional 'ToolsWorkspaceLauncher') { throw 'Tools launcher stayed visible in a new draft' }
            SelectNav 'Settings'
            SelectSettingsCategory 'Models'
            SetValue 'ProviderKey' 'ixture-rejected-ke'
            if (!$shell.AppActivate($script:process.Id)) { throw 'Could not activate the masked API-key input' }
            $key = WaitForBounds 'ProviderKey'
            [KronoWindowCapture]::SetCursorPos([int]($key.Left + $key.Width / 2), [int]($key.Top + $key.Height / 2)) | Out-Null
            [KronoWindowCapture]::ClickMouse(2, 4, 0) | Out-Null
            Start-Sleep -Milliseconds 180
            if (!(Find 'ProviderKey').Current.HasKeyboardFocus) { throw 'The masked API-key field did not receive focus' }
            [KronoWindowCapture]::PressExtendedKey(0x24) | Out-Null
            [KronoWindowCapture]::PressExtendedKey(0x27) | Out-Null
            [KronoWindowCapture]::PressExtendedKey(0x27) | Out-Null
            [KronoWindowCapture]::PressExtendedKey(0x26) | Out-Null
            Start-Sleep -Milliseconds 100
            [KronoWindowCapture]::TypeText('f') | Out-Null
            [KronoWindowCapture]::PressExtendedKey(0x28) | Out-Null
            Start-Sleep -Milliseconds 100
            [KronoWindowCapture]::TypeText('y') | Out-Null
            Start-Sleep -Milliseconds 250
            Invoke 'Test connection' -ByName
            Find 'ErrorNotice' | Out-Null
            Start-Sleep -Milliseconds 5200
            $notice = Find 'ErrorNotice'
            Add-Type -AssemblyName System.Windows.Forms
            $oldClipboard = [Windows.Forms.Clipboard]::GetDataObject()
            try {
                Invoke 'CopyError'
                $deadline = (Get-Date).AddSeconds(3)
                do {
                    $copied = Get-Clipboard -Raw
                    if ($copied -match 'HTTP 401') { break }
                    Start-Sleep -Milliseconds 80
                } while ((Get-Date) -lt $deadline)
                if ($copied -notmatch 'HTTP 401' -or $copied -notmatch 'rejected the API key') {
                    throw 'Copy error did not include the reason and status'
                }
            } finally {
                if ($oldClipboard) { [Windows.Forms.Clipboard]::SetDataObject($oldClipboard, $true) }
                else { [Windows.Forms.Clipboard]::Clear() }
            }
            if ((Find 'ErrorMessage').Current.Name -notmatch 'HTTP 401') { throw 'The connection error did not show its HTTP status' }
            $close = $notice.FindFirst([Windows.Automation.TreeScope]::Descendants,
                [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, 'CloseButton'))
            $close.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            SelectSettingsCategory 'Diagnostics'
            $log = Find 'DiagnosticLogContents'
            if ($log.Current.ClassName -eq 'TextBox') { throw 'Diagnostics still places the logs in an input box' }
            $data = $log.GetCurrentPattern([Windows.Automation.TextPattern]::Pattern).DocumentRange.GetText(-1)
            if ($data -notmatch 'run [0-9a-f-]+ completed' -or $data -notmatch 'reason=credential-rejected http=401' -or $data -match 'fixture-rejected-key') {
                throw 'Agent and authentication outcomes were not safely recorded in Diagnostics'
            }
            [IO.File]::WriteAllText((Join-Path $ReportDirectory 'native-errors.log.previous'),
                ("older diagnostic entry`n" * 10000) + ('x' * 900) + "`nlatest diagnostic entry`n")
            (Find 'DiagnosticLogPicker').GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
            $option = (Find 'Previous app errors' -ByName).Current.BoundingRectangle
            [KronoWindowCapture]::SetPhysicalCursorPos([int]($option.Left + $option.Width / 2), [int]($option.Top + $option.Height / 2)) | Out-Null
            [KronoWindowCapture]::ClickMouse(2, 4, 0) | Out-Null
            $deadline = (Get-Date).AddSeconds(3)
            do {
                $logText = $log.GetCurrentPattern([Windows.Automation.TextPattern]::Pattern).DocumentRange.GetText(-1)
                if ($logText -match 'latest diagnostic entry') { break }
                Start-Sleep -Milliseconds 50
            } while ((Get-Date) -lt $deadline)
            if ($logText -notmatch 'latest diagnostic entry' -or $logText.Length -gt 26000) { throw 'Diagnostics did not load a bounded tail of the selected log' }
            $diagnosticsScroll = (Find 'DiagnosticsPageScroll').GetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern)
            if ($diagnosticsScroll.Current.HorizontallyScrollable -or !$diagnosticsScroll.Current.VerticallyScrollable) {
                throw 'Diagnostic logs did not wrap and scroll vertically with the page'
            }
            SelectSettingsCategory 'Appearance'
            $preview = (Find 'LiveMarkdownEditing').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
            if ($preview.Current.ToggleState -eq [Windows.Automation.ToggleState]::On) { $preview.Toggle() }
            SelectNav 'Chats'
            SetValue 'Composer' 'NATIVE_STOP_PROOF'
            Invoke 'Send' -ByName
            WaitForRenderedReply 'Run stopped. The request exceeded the model'
            $stopped = (Find 'Work details' -ByName).GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
            if ($stopped.Current.ExpandCollapseState -ne [Windows.Automation.ExpandCollapseState]::Expanded) { throw 'Work closed when the run stopped without a final answer' }
            Find 'Reasoning retained before the stop.' -ByName | Out-Null
            Invoke 'Projects' -ByName
            Invoke 'New project' -ByName
            SetValue 'ProjectName' 'Tree pane fixture'
            $projectFolder = Join-Path $ReportDirectory 'native-tree-root'
            New-Item -ItemType Directory -Path $projectFolder -Force | Out-Null
            Set-Content -LiteralPath (Join-Path $projectFolder 'TreeAlpha.txt') -Value 'File tree preview fixture'
            Invoke ('Add folder' + [char]0x2026) -ByName
            SetValue 'ProjectFolderPath' $projectFolder
            Invoke 'Add folder' -ByName
            Find 'Remove folder' -ByName | Out-Null
            Invoke 'Save project' -ByName
            Find 'Edit project' -ByName | Out-Null
            Invoke 'Back to chat' -ByName
            Invoke '+ New chat' -ByName
            Invoke 'ChatProjectButton'
            SelectChoice 'ChatProjectSelector' 'Tree pane fixture' -ClosesOwner
            SelectChoice 'Mode' 'agent'
            SelectChoice 'Permissions' 'project'
            SetValue 'Composer' 'NATIVE_PROJECT_FOLDER_PROOF'
            Invoke 'Send' -ByName
            WaitForRenderedReply 'Project file read and written.'
            if ((Get-Content -LiteralPath (Join-Path $projectFolder 'project-write-proof.txt') -Raw) -ne 'Written by the project file tool.') {
                throw 'The project file tool reported success without writing the file'
            }
            $projectWork = (Find 'Work details' -ByName).GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
            $projectWork.Expand()
            $separator = [char]0x00B7
            Find "List files $separator native-tree-root" -ByName | Out-Null
            Find "Read file $separator native-tree-root\TreeAlpha.txt" -ByName | Out-Null
            (Find 'ToolCall-native-project-list').GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
            if ((ConvertFrom-Json (Find 'ToolInput-native-project-list').Current.Name).path -ne '.') {
                throw 'The display change altered the tool path in raw JSON'
            }
            $projectWork.Collapse()
            Invoke 'ToolsWorkspaceLauncher'
            Invoke 'Files' -ByName
            function ClickTreeLabel([string]$name) {
                if (!$shell.AppActivate($script:process.Id)) { throw 'Could not activate the file tree' }
                $tree = Find 'Project files' -ByName
                $condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $name)
                $deadline = (Get-Date).AddSeconds(5)
                do {
                    $entry = $tree.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
                    if ($entry -and !$entry.Current.BoundingRectangle.IsEmpty) { break }
                    Start-Sleep -Milliseconds 80
                } while ((Get-Date) -lt $deadline)
                if (!$entry) { throw "Missing label $name under the project tree" }
                $rect = $entry.Current.BoundingRectangle
                if ($rect.IsEmpty -or $rect.Width -le 0) { throw "No clickable bounds for project file $name" }
                [KronoWindowCapture]::SetCursorPos([int]($rect.Left + $rect.Width / 2), [int]($rect.Top + $rect.Height / 2)) | Out-Null
                [KronoWindowCapture]::ClickMouse(2, 4, 0) | Out-Null
                Start-Sleep -Milliseconds 650
            }
            Start-Sleep -Milliseconds 350
            ClickTreeLabel 'native-tree-root'
            ClickTreeLabel 'TreeAlpha.txt'
            WaitForBounds 'SideFilePreview' | Out-Null
            if ((Find 'FilePreviewText').Current.Name -notmatch '^1\s+File tree preview fixture') { throw 'The file preview did not number its first line' }
            ClickTreeLabel 'TreeAlpha.txt'
            if ((FindOptional 'SideFilePreview').Current.BoundingRectangle.Height -gt 0) { throw 'Clicking the project tree file again did not close it' }
            ClickTreeLabel 'TreeAlpha.txt'
            WaitForBounds 'SideFilePreview' | Out-Null
            Invoke 'ToolsWorkspaceLauncher'
            TestStreamingLayout 'NATIVE_SCROLL_PROOF'
            Invoke '+ New chat' -ByName
            SetValue 'Composer' 'Please fix calculator buttons'
            Invoke 'Send' -ByName
            WaitForRenderedReply 'The calculator buttons have been repaired.'
            $titledChat = Find 'Fix calculator buttons' -ByName
            $chatActions = $titledChat.FindFirst([Windows.Automation.TreeScope]::Descendants,
                [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, 'Chat actions'))
            $chatActions.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            Invoke ('Rename chat' + [char]0x2026) -ByName
            SetValue 'ChatRenameInput' 'My calculator chat'
            Invoke 'Rename' -ByName
            Find 'My calculator chat' -ByName | Out-Null
            Write-Output 'NATIVE_SMOKE_PASS: ordered work, diagnostics, error copying, and automatic and manual chat names'
            return
        }
        if ($env:KRONO_SMOKE_SCOPE -in @('project-list-ui','project-draft-ui')) {
            SelectNav 'Chats'
            Invoke 'Projects' -ByName
            foreach ($name in @('Alpha project', 'Zulu project')) {
                Invoke 'New project' -ByName
                Find 'Create project' -ByName | Out-Null
                SetValue 'ProjectName' $name
                Invoke 'Save project' -ByName
                Find ('New chat in ' + $name) -ByName | Out-Null
            }
            if ($env:KRONO_SMOKE_SCOPE -eq 'project-draft-ui') {
                Invoke-RestMethod -Method Post ($Fixture + '/seed-project-order-chats') | Out-Null
                function OpenOverviewProject([string]$Name) {
                    $condition = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, $Name)
                    $row = $script:window.FindAll([Windows.Automation.TreeScope]::Descendants, $condition) |
                        Where-Object { $_.Current.AutomationId -like 'ProjectRow-*' } | Select-Object -First 1
                    if (!$row) { throw "Project overview row not found: $Name" }
                    $row.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
                }
                OpenOverviewProject 'Zulu project'
                Find 'What would you like to work on?' -ByName | Out-Null
                if ((Find 'ChatProjectButton').Current.Name -ne 'Zulu project') { throw 'Empty project did not open as a draft' }
                function CheckComposerDraft([string]$Expected) {
                    $text = (Find 'Composer').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
                    if ($text -cne $Expected) { throw 'A draft was lost or appeared in the wrong conversation' }
                }
                SetValue 'Composer' 'Zulu draft'
                Invoke 'New chat in Alpha project' -ByName
                CheckComposerDraft ''
                SetValue 'Composer' 'Alpha draft'
                Invoke 'New chat in Zulu project' -ByName
                CheckComposerDraft 'Zulu draft'
                $name = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, 'New chat')
                if ($script:window.FindFirst([Windows.Automation.TreeScope]::Descendants, $name)) { throw 'Draft appeared in the sidebar without a message' }
                SelectChoice 'Permissions' 'project'
                UseFixtureModel
                SelectConfiguredModel 'gpt-5-mini'
                Invoke 'ComposerModelButton'
                $effort = (Find 'Reasoning effort' -ByName).GetCurrentPattern([Windows.Automation.RangeValuePattern]::Pattern)
                $expectedEffort = $effort.Current.Maximum
                $effort.SetValue($expectedEffort)
                Invoke 'ComposerModelButton'
                Invoke '+ New chat' -ByName
                if ((Find 'ChatProjectButton').Current.Name -ne 'Zulu project') { throw 'New chat did not default to the last active project' }
                SelectNav 'Settings'
                SelectSettingsCategory 'Conversations'
                SelectChoice 'Newchatproject' 'No project'
                SelectNav 'Chats'
                Invoke '+ New chat' -ByName
                if ((Find 'ChatProjectButton').Current.Name -eq 'Zulu project') { throw 'No project mode retained the project' }
                CheckComposerDraft ''
                SetValue 'Composer' 'No project draft'
                SelectConfiguredModel 'gpt-native-fixture-model'
                SelectChoice 'Permissions' 'ask'
                Invoke 'New chat in Zulu project' -ByName
                CheckComposerDraft 'Zulu draft'
                if ((Find 'ComposerModelButton').Current.Name -ne 'gpt-5-mini') { throw 'Project model was not retained' }
                $permissions = (Find 'Permissions').GetCurrentPattern([Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
                if ($permissions[0].Current.Name -ne 'project') { throw 'Project permissions were not retained' }
                Invoke 'ComposerModelButton'
                $effort = (Find 'Reasoning effort' -ByName).GetCurrentPattern([Windows.Automation.RangeValuePattern]::Pattern)
                if ($effort.Current.Value -ne $expectedEffort) { throw 'Project reasoning effort was not retained' }
                Invoke 'ComposerModelButton'
                SelectNav 'Settings'
                SelectSettingsCategory 'Conversations'
                SelectChoice 'Newchatproject' 'Choose a project'
                SelectChoice 'FixedNewChatProject' 'Alpha project'
                SelectNav 'Chats'
                Invoke '+ New chat' -ByName
                if ((Find 'ChatProjectButton').Current.Name -ne 'Alpha project') { throw 'New chat did not use the configured project' }
                SelectNav 'Settings'
                SelectSettingsCategory 'Conversations'
                SelectChoice 'Newchatproject' 'Current project'
                SelectNav 'Chats'
                Invoke 'New chat in Zulu project' -ByName
                Invoke '+ New chat' -ByName
                if ((Find 'ChatProjectButton').Current.Name -ne 'Zulu project') { throw 'New chat did not use the current project' }
                Invoke 'Projects' -ByName
                Find 'New project' -ByName | Out-Null
                OpenOverviewProject 'Alpha project'
                Find 'Most recent project message' -ByName | Out-Null
                Write-Output 'NATIVE_SMOKE_PASS: last active project chat, unsent draft, and independent model, effort and permission defaults'
                return
            }
            function ProjectBounds([string]$label) {
                $condition = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, $label)
                $deadline = (Get-Date).AddSeconds(5)
                do {
                    try {
                        $elements = $script:window.FindAll([Windows.Automation.TreeScope]::Descendants, $condition)
                        $visible = $elements | Where-Object { !$_.Current.IsOffscreen } |
                            Sort-Object { $_.Current.BoundingRectangle.Left } -Descending | Select-Object -First 1
                        if ($visible) { return $visible.Current.BoundingRectangle }
                    } catch {
                        if ($_.FullyQualifiedErrorId -notmatch 'ElementNotAvailableException') { throw }
                    }
                    Start-Sleep -Milliseconds 100
                } while ((Get-Date) -lt $deadline)
                throw "Project or chat row not visible: $label"
            }
            function DragProject($from, $to, [bool]$before, [string]$preview = '') {
                (New-Object -ComObject WScript.Shell).AppActivate($script:process.Id) | Out-Null
                $x = [int]($from.Left + $from.Width / 2)
                $y = [int]($from.Top + $from.Height / 2)
                $targetX = [int]($to.Left + $to.Width / 2)
                $targetY = [int]$(if ($before) { $to.Top - 8 } else { $to.Bottom + 8 })
                [KronoWindowCapture]::SetCursorPos($x, $y) | Out-Null
                Start-Sleep -Milliseconds 80
                [KronoWindowCapture]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero)
                try {
                    foreach ($step in 1..12) {
                        [KronoWindowCapture]::SetCursorPos([int]($x + ($targetX - $x) * $step / 12), [int]($y + ($targetY - $y) * $step / 12)) | Out-Null
                        [KronoWindowCapture]::mouse_event(1, 0, 2, 0, [UIntPtr]::Zero)
                        Start-Sleep -Milliseconds 35
                    }
                    if ($preview) { Capture $preview -Screen }
                    Start-Sleep -Milliseconds 300
                } finally { [KronoWindowCapture]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero) }
                Start-Sleep -Milliseconds 350
            }
            function AssertProjectOrder([string]$first, [string]$second) {
                foreach ($prefix in @('New chat in ', 'Collapse ')) {
                    $upper = (ProjectBounds ($prefix + $first)).Top
                    $lower = (ProjectBounds ($prefix + $second)).Top
                    if ($upper -ge $lower) { throw "Incorrect project order in $prefix" }
                }
            }
            AssertProjectOrder 'Alpha project' 'Zulu project'
            $zulu = ProjectBounds 'Zulu project'
            $alpha = ProjectBounds 'Alpha project'
            DragProject $zulu $alpha $true 'native-project-drag-preview.png'
            AssertProjectOrder 'Zulu project' 'Alpha project'
            DragProject (ProjectBounds 'Collapse Zulu project') (ProjectBounds 'Collapse Alpha project') $false
            AssertProjectOrder 'Alpha project' 'Zulu project'
            Capture 'native-project-list.png'
            Invoke-RestMethod -Method Post ($Fixture + '/seed-project-order-chats') | Out-Null
            $projectToOpen = ProjectBounds 'Alpha project'
            [KronoWindowCapture]::SetCursorPos([int]($projectToOpen.Left + $projectToOpen.Width / 2), [int]($projectToOpen.Top + $projectToOpen.Height / 2)) | Out-Null
            [KronoWindowCapture]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero)
            [KronoWindowCapture]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
            Find 'Most recent project message' -ByName | Out-Null
            if ((ProjectBounds 'Alpha second').Top -ge (ProjectBounds 'Alpha first').Top) { throw 'Default project chat order was not recent activity' }
            SelectNav 'Settings'
            SelectSettingsCategory 'Conversations'
            SelectChoice 'Projectconversationorder' 'Manual'
            SelectNav 'Chats'
            if ((ProjectBounds 'Alpha second').Top -ge (ProjectBounds 'Alpha first').Top) { throw 'Switching to manual changed the current order' }
            DragProject (ProjectBounds 'Alpha first') (ProjectBounds 'Alpha second') $true 'native-project-chat-drag.png'
            if ((ProjectBounds 'Alpha first').Top -ge (ProjectBounds 'Alpha second').Top) { throw 'Chat drag did not change its order' }
            SelectNav 'Settings'
            SelectSettingsCategory 'Conversations'
            SelectChoice 'Projectconversationorder' 'Recent activity'
            SelectNav 'Chats'
            if ((ProjectBounds 'Alpha second').Top -ge (ProjectBounds 'Alpha first').Top) { throw 'Recent activity did not restore chronological order' }
            SelectNav 'Settings'
            SelectSettingsCategory 'Conversations'
            SelectChoice 'Projectconversationorder' 'Manual'
            SelectNav 'Chats'
            DragProject (ProjectBounds 'Outside project') (ProjectBounds 'Alpha first') $true
            DragProject (ProjectBounds 'Alpha second') (ProjectBounds 'Outside project') $false 'native-project-drag-boundary.png'
            if ((ProjectBounds 'Alpha first').Top -ge (ProjectBounds 'Alpha second').Top -or
                (ProjectBounds 'Alpha second').Top -ge (ProjectBounds 'Outside project').Top) { throw 'Drag did not stop at the project boundary' }
            Invoke 'New chat in Alpha project' -ByName
            Find 'What would you like to work on?' -ByName | Out-Null
            if ($script:window.FindFirst([Windows.Automation.TreeScope]::Descendants, (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, 'New chat')))) { throw 'An unsent draft appeared in the sidebar' }
            if ((Find 'ChatProjectButton').Current.Name -ne 'Alpha project') { throw 'New chat did not open in the project' }
            $permissions = (Find 'Permissions').GetCurrentPattern([Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
            if ($permissions.Count -ne 1 -or $permissions[0].Current.Name -ne 'project') { throw 'New project chat did not reuse permissions' }
            SelectChoice 'Permissions' 'ask'
            Invoke '+ New chat' -ByName
            SelectChoice 'Permissions' 'project'
            Invoke 'New chat in Alpha project' -ByName
            $permissions = (Find 'Permissions').GetCurrentPattern([Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
            if ($permissions.Count -ne 1 -or $permissions[0].Current.Name -ne 'ask') { throw 'Project draft did not retain its own permissions' }
            UseFixtureModel
            SelectChoice 'Mode' 'chat'
            SetValue 'Composer' 'Project draft fixture'
            Invoke 'Send' -ByName
            WaitForRenderedReply 'Native fixture response.'
            Invoke 'Chat actions' -ByName
            Invoke ('Move to project' + [char]0x2026) -ByName
            Find 'ChatProjectSelector' | Out-Null
            SelectChoice 'ChatProjectSelector' 'Zulu project' -ClosesOwner
            $deadline = (Get-Date).AddSeconds(5)
            do {
                $selectedProject = (Find 'ChatProjectButton').Current.Name
                if ($selectedProject -eq 'Zulu project') { break }
                Start-Sleep -Milliseconds 100
            } while ((Get-Date) -lt $deadline)
            if ($selectedProject -ne 'Zulu project') {
                throw 'Manual project move did not update the active chat'
            }
            Invoke 'Projects' -ByName
            Invoke 'Edit project' -ByName
            Find 'Edit project' -ByName | Out-Null
            Find 'Source folders' -ByName | Out-Null
            Capture 'native-project-editor.png'
            Invoke 'Cancel' -ByName
            function ZuluRowRuntimeId {
                $zuluName = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, 'Zulu project')
                $row = $script:window.FindAll([Windows.Automation.TreeScope]::Descendants, $zuluName) |
                    Where-Object { $_.Current.AutomationId -like 'ProjectRow-*' } | Select-Object -First 1
                if (!$row) { throw 'Zulu project row not found on the overview' }
                return ($row.GetRuntimeId() -join ',')
            }
            Find 'New project' -ByName | Out-Null
            $zuluRowId = ZuluRowRuntimeId
            Invoke ('Delete project' + [char]0x2026) -ByName
            Find 'Delete Alpha project?' -ByName | Out-Null
            Invoke 'Delete project' -ByName
            Find 'New chat in Zulu project' -ByName | Out-Null
            $deleted = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, 'New chat in Alpha project')
            $deadline = (Get-Date).AddSeconds(5)
            do {
                $staleRow = $script:window.FindFirst([Windows.Automation.TreeScope]::Descendants, $deleted)
                if (!$staleRow) { break }
                Start-Sleep -Milliseconds 100
            } while ((Get-Date) -lt $deadline)
            if ($staleRow) { throw 'Deleted project remained on the overview' }
            $remainingRowId = ZuluRowRuntimeId
            if ($remainingRowId -ne $zuluRowId) { throw 'Deleting a project rebuilt the unaffected project row' }
            Write-Output 'NATIVE_SMOKE_PASS: project and chat drag ordering, project boundaries, new chat permissions, manual move, and deletion'
            return
        }
        if ($env:KRONO_SMOKE_SCOPE -eq 'browser-feedback') {
            SelectNav 'Browser'
            SetValue 'BrowserAddress' ($Fixture + '/probe')
            PressEnterOn 'BrowserAddress'
            Find 'Native browser fixture' -ByName | Out-Null
            Invoke 'Add bookmark' -ByName
            Invoke 'Save bookmark' -ByName
            Invoke 'Edit bookmark' -ByName
            $savedLink = (Find 'BookmarkLink').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
            if ($savedLink -ne ($Fixture + '/probe')) { throw 'The bookmark editor did not prefill the current link' }
            SetValue 'BookmarkName' 'Renamed fixture bookmark'
            SetValue 'BookmarkLink' ($Fixture + '/probe?bookmark=1')
            Invoke 'Save bookmark' -ByName
            Find 'Renamed fixture bookmark' -ByName | Out-Null
            RightClick 'BrowserBookmark0'
            Invoke 'Delete bookmark' -ByName
            if (FindOptional 'BrowserBookmark0') { throw 'The bookmark remained in the bar after deletion' }
            $add = (Find 'WorkspaceAddTab').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)
            1..5 | ForEach-Object { $add.Invoke() }
            $items = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::TabItem)
            $deadline = (Get-Date).AddSeconds(5)
            do {
                $tabCount = $script:window.FindAll([Windows.Automation.TreeScope]::Descendants, $items).Count
                if ($tabCount -eq 6) { break }
                Start-Sleep -Milliseconds 100
            } while ((Get-Date) -lt $deadline)
            if ($tabCount -ne 6) { throw 'Rapid add did not create all browser tabs' }
            $toolbar = (Find 'BrowserMoreOptions').Current.BoundingRectangle
            [KronoWindowCapture]::SetCursorPos([int]($toolbar.Left + $toolbar.Width / 2), [int]($toolbar.Top + $toolbar.Height / 2)) | Out-Null
            [KronoWindowCapture]::mouse_event(1, 1, 0, 0, [UIntPtr]::Zero)
            Start-Sleep -Milliseconds 350
            Capture 'browser-rapid-tabs.png' -Screen
            $close = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, 'Close tab')
            $closeButtons = @($script:window.FindAll([Windows.Automation.TreeScope]::Descendants, $close))
            if ($closeButtons.Count -lt 3) { throw 'The new browser tabs did not expose close controls' }
            foreach ($button in $closeButtons[1..2]) { $button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke() }
            $deadline = (Get-Date).AddSeconds(5)
            do {
                $tabCount = $script:window.FindAll([Windows.Automation.TreeScope]::Descendants, $items).Count
                if ($tabCount -eq 4) { break }
                Start-Sleep -Milliseconds 100
            } while ((Get-Date) -lt $deadline)
            if ($tabCount -ne 4) { throw 'Rapid close did not remove both browser tabs' }
            Invoke 'BrowserMoreOptions'
            Invoke 'BrowserMenuClock'
            Find 'BrowserHistory' | Out-Null
            Capture 'browser-history.png'
            Write-Output 'NATIVE_SMOKE_PASS: bookmark create/edit/delete, rapid browser tab creation and closure, and history'
            return
        }
        if ($env:KRONO_SMOKE_SCOPE -eq 'desktop-notices') {
            Invoke-RestMethod ($Fixture + '/seed-unavailable-models') -Method Post | Out-Null
            SelectNav 'Settings'
            SelectSettingsCategory 'Models'
            SelectChoice 'Provider' 'Ollama'
            $empty = Find 'ModelCatalogStatus'
            $emptyStates = @('Could not load models', 'No models available')
            $deadline = (Get-Date).AddSeconds(8)
            while ($empty.Current.Name -notin $emptyStates -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 100 }
            Capture 'native-model-discovery-failure.png' -Screen
            $toast = FindOptional 'ErrorNotice'
            if ($empty.Current.Name -notin $emptyStates -or $toast) {
                throw "Unexpected model failure display. Dropdown: $($empty.Current.Name). Toast shown: $([bool]$toast)"
            }
            SelectSettingsCategory 'Updates'
            $check = Find 'Check for updates' -ByName
            $checkTop = $check.Current.BoundingRectangle.Top
            Invoke 'Check for updates' -ByName
            $notice = $null
            $deadline = (Get-Date).AddSeconds(34)
            do {
                $notice = FindOptional 'SuccessNotice'
                if (!$notice) { $notice = FindOptional 'ErrorNotice' }
                if (!$notice) { Start-Sleep -Milliseconds 100 }
            } while (!$notice -and (Get-Date) -lt $deadline)
            if (!$notice -or $notice.Current.AutomationId -ne 'SuccessNotice' -or (FindOptional 'UpdateCheckStatus')) { throw 'The public release could not be checked successfully' }
            if ([Math]::Abs($check.Current.BoundingRectangle.Top - $checkTop) -gt 1) { throw 'The update notification shifted Settings' }
            SelectSettingsCategory 'Models'
            SelectChoice 'Provider' 'OpenAI'
            SetValue 'ProviderKey' 'fixture-rejected-key'
            $models = WaitForBounds 'ModelsHeading'
            Invoke 'Test connection' -ByName
            $errorNotice = Find 'ErrorNotice'
            Start-Sleep -Milliseconds 5200
            if ([Math]::Abs((WaitForBounds 'ModelsHeading').Top - $models.Top) -gt 1) { throw 'The persistent error shifted Settings' }
            if ((Find 'ErrorMessage').Current.Name -notmatch 'HTTP 401') { throw 'The error card did not show its HTTP status' }
            $close = $errorNotice.FindFirst([Windows.Automation.TreeScope]::Descendants,
                [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, 'CloseButton'))
            $close.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            $deadline = (Get-Date).AddSeconds(3)
            do {
                $remaining = FindOptional 'ErrorNotice'
                if (!$remaining -or $remaining.Current.BoundingRectangle.IsEmpty) { break }
                Start-Sleep -Milliseconds 100
            } while ((Get-Date) -lt $deadline)
            if (($remaining -and !$remaining.Current.BoundingRectangle.IsEmpty) -or [Math]::Abs((WaitForBounds 'ModelsHeading').Top - $models.Top) -gt 1) {
                throw 'Closing the persistent error did not leave Settings in place'
            }
            Write-Output 'NATIVE_SMOKE_PASS: floating update and persistent error notices, details and dismissal without layout changes'
            return
        }
        if ($env:KRONO_SMOKE_SCOPE -eq 'dropdown-empty-ui') {
            SelectNav 'Scheduled tasks'
            Invoke '+ New task' -ByName
            $provider = (Find 'ScheduleProvider').GetCurrentPattern([Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
            if ($provider.Count -ne 1 -or $provider[0].Current.Name -ne 'OpenAI') { SelectChoice 'ScheduleProvider' 'OpenAI' }
            $picker = (Find 'ScheduleModel').GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
            $trigger = (Find 'ScheduleModel').Current.BoundingRectangle
            $picker.Expand()
            $label = Find 'EmptyDropdownMessage'
            Start-Sleep -Milliseconds 200
            $empty = $label.Current.BoundingRectangle
            Capture 'native-empty-dropdown.png' -Screen
            if ($empty.IsEmpty -or $empty.Height -lt 15) { throw 'Empty dropdown did not leave room for its label' }
            $leftInset = $empty.Left - $trigger.Left
            $rightInset = $trigger.Right - $empty.Right
            if ($leftInset -lt 10 -or $leftInset -gt 32 -or [Math]::Abs($leftInset - $rightInset) -gt 2) {
                throw "Empty dropdown did not match its trigger. Label: $empty. Trigger: $trigger"
            }
            Write-Output 'NATIVE_SMOKE_PASS: empty dropdown label is readable and surface matches trigger width'
            return
        }
        if ($env:KRONO_SMOKE_SCOPE -eq 'games-lifecycle') {
            TestGameSaveLifecycle
            Write-Output 'NATIVE_SMOKE_PASS: viewport game previews and untouched, played, and restarted save lifecycles'
            return
        }
        if ($env:KRONO_SMOKE_SCOPE -eq 'tray-lifecycle') {
            TestAgentBrowser
            $address = (Find 'BrowserAddress').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
            if ($address -notlike '*/agent-browser-next') { throw 'Agent Browser did not display the followed page address' }
            $hwnd = $script:process.MainWindowHandle
            $windowPattern.Close()
            $deadline = (Get-Date).AddSeconds(5)
            while ([KronoWindowCapture]::IsWindowVisible($hwnd) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 100 }
            if ([KronoWindowCapture]::IsWindowVisible($hwnd) -or $script:process.HasExited) { throw 'The native window did not hide into the running tray instance' }
            ReopenTrayWorkspace $hwnd
            $restoredAddress = (Find 'BrowserAddress').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
            if ($address -ne $restoredAddress -or !(FindOptional 'Composer') -or !(FindOptional 'AgentBrowserTab')) {
                throw 'Reopening from tray lost the agent browser tab, address or conversation split'
            }
            SelectNav 'Browser'
            if (FindOptional 'AgentBrowserTab') { throw 'Agent tabs were visible in the main browser by default' }
            Invoke 'BrowserMoreOptions'
            $visibility = Find 'BrowserShowAgentTabs'
            $visibility.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
            Find 'AgentBrowserTab' | Out-Null
            Write-Output 'NATIVE_SMOKE_PASS: real agent browser navigation and shortcut restoration of the original tray window and browser split'
            return
        }
        if ($env:KRONO_SMOKE_SCOPE -eq 'runtime-workspaces') {
            TestWorkspaceInputs
            TestAgentBrowser
            Capture 'native-agent-browser-split.png'
            SetValue 'Composer' 'NATIVE_COMMAND_PROOF'
            Invoke 'Send' -ByName
            Invoke 'Allow once' -ByName
            WaitForRenderedReply 'Native command fixture response.'
            $agentTerminal = Find 'TerminalOutput'
            $agentOutput = $agentTerminal.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
            if ($agentTerminal.Current.Name -ne 'Agent terminal' -or $agentOutput -notmatch 'native-command-proof' -or $agentOutput -notmatch '\b42\b') { throw 'The agent terminal did not show the real command and its output' }
            Find 'Composer' | Out-Null
            SetValue 'Composer' 'NATIVE_TRAY_PROOF'
            Invoke 'Send' -ByName
            $deadline = (Get-Date).AddSeconds(10)
            do { $proof = Invoke-RestMethod ($Fixture + '/tray-proof'); Start-Sleep -Milliseconds 100 } while (!$proof.working -and (Get-Date) -lt $deadline)
            if (!$proof.working) { throw 'Agent run never reached the provider before hiding to the tray' }
            $hwnd = $script:process.MainWindowHandle
            $windowPattern.Close()
            $deadline = (Get-Date).AddSeconds(5)
            while ([KronoWindowCapture]::IsWindowVisible($hwnd) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 100 }
            if ([KronoWindowCapture]::IsWindowVisible($hwnd) -or $script:process.HasExited) { throw 'The native window did not hide into the running tray instance' }
            Invoke-RestMethod -Method Post ($Fixture + '/finish-tray-proof') | Out-Null
            $deadline = (Get-Date).AddSeconds(10)
            do { $proof = Invoke-RestMethod ($Fixture + '/tray-proof'); Start-Sleep -Milliseconds 100 } while (!$proof.completed -and (Get-Date) -lt $deadline)
            if (!$proof.completed -or $script:process.HasExited -or [KronoWindowCapture]::IsWindowVisible($hwnd)) { throw 'The agent did not save its finished response while the app remained in the tray' }
            ReopenTrayWorkspace $hwnd
            $restored = (Find 'TerminalOutput').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
            if ($restored -ne $agentOutput -or !(FindOptional 'Composer')) { throw 'Reopening from tray lost the active conversation or its Terminal split' }
            Write-Output 'NATIVE_SMOKE_PASS: PTY, blank-tab reload, separate agent browser, tray completion and active split restoration'
            return
        }
        if ($env:KRONO_SMOKE_SCOPE -eq 'markdown-ui') {
            UseFixtureModel
            SelectNav 'Chats'
            Invoke 'ComposerModelButton'
            Find 'QuickChatModelPicker' | Out-Null
            Find 'Composer' | Out-Null
            Invoke 'ComposerModelButton'
            SelectNav 'Settings'
            SelectSettingsCategory 'Instructions'
            Invoke 'Edit global instructions' -ByName
            $editor = (Find 'GlobalInstructions').Current.BoundingRectangle
            $save = (Find 'Save instructions' -ByName).Current.BoundingRectangle
            if ($editor.Width -lt 440 -or $editor.Height -lt 220 -or $save.Bottom -gt $script:window.Current.BoundingRectangle.Bottom) {
                throw 'Global editor did not use the available settings viewport'
            }
            Invoke 'Cancel' -ByName
            TestLiveMarkdown
            Write-Output 'NATIVE_SMOKE_PASS: inline reasoning panel and viewport-sized Markdown instructions editor'
            return
        }
        if ($env:KRONO_SMOKE_SCOPE -eq 'local-model-ui') {
            SelectNav 'Settings'
            SelectSettingsCategory 'Models'
            SelectChoice 'Provider' 'Local Model'
            if (FindOptional 'ProviderEndpoint') { throw 'Automatic local discovery showed a manual endpoint' }
            if (FindOptional 'ProviderKey') { throw 'Automatic local discovery showed a key field' }
            Find 'native-discovered-model:latest · Jan' -ByName | Out-Null
            SelectConfiguredModel 'alpha-discovered-model:latest · Jan'
            SelectConfiguredModel 'native-discovered-model:latest · Jan'
            SelectNav 'Chats'
            SetValue 'Composer' 'NATIVE_AUTOMATIC_LOCAL_MODEL'
            Invoke 'Send' -ByName
            WaitForRenderedReply 'Automatically discovered local model replied.'
            Write-Output 'NATIVE_SMOKE_PASS: first detected local model, manual selection, and routed completion'
            return
        }
        if ($env:KRONO_SMOKE_SCOPE -eq 'model-recovery-ui') {
            Invoke-RestMethod -Method Post ($Fixture + '/seed-model-recovery') | Out-Null
            SelectNav 'Settings'
            SelectSettingsCategory 'Models'
            $defaultProvider = (Find 'Provider').GetCurrentPattern([Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
            if ($defaultProvider.Count -ne 1 -or $defaultProvider[0].Current.Name -ne 'OpenAI') { throw 'Models did not open with the OpenAI provider selected' }
            Invoke 'Test connection' -ByName
            Find 'Enter an API key to test the connection.' -ByName | Out-Null
            $keyBounds = (Find 'ProviderKey').Current.BoundingRectangle
            $eye = Find 'Show password' -ByName
            if ($eye.Current.BoundingRectangle.Left -lt $keyBounds.Right - 60) { throw 'The reveal button was not on the right of the key field' }
            $eye.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
            Find 'Hide password' -ByName | Out-Null
            SetValue 'ProviderKeyRevealed' 'fixture-provider-key'
            (Find 'Hide password' -ByName).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
            $key = Find 'ProviderKey'
            $key.SetFocus()
            $heading = (Find 'Models' -ByName).Current.BoundingRectangle
            [KronoWindowCapture]::SetCursorPos([int]($heading.Left + $heading.Width / 2), [int]($heading.Top + $heading.Height / 2)) | Out-Null
            [KronoWindowCapture]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero)
            [KronoWindowCapture]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
            Start-Sleep -Milliseconds 150
            if ($key.Current.HasKeyboardFocus -or
                [Windows.Automation.AutomationElement]::FocusedElement.Current.ControlType -eq [Windows.Automation.ControlType]::Edit) {
                throw 'Clicking outside left an editor focused'
            }
            Invoke 'Test connection' -ByName
            Find 'OpenAI connection successful.' -ByName | Out-Null
            SelectChoice 'Provider' 'Ollama'
            $check = (Find 'fixture-first' -ByName).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
            $check.Toggle()
            if ($check.Current.ToggleState -ne [Windows.Automation.ToggleState]::Off) { throw 'Model visibility checkbox did not turn off' }
            SelectConfiguredModel 'fixture-preferred'
            SelectNav 'Chats'
            $mode = (Find 'Mode').GetCurrentPattern([Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
            if ($mode.Count -ne 1 -or $mode[0].Current.Name -ne 'agent') { throw 'New chats did not default to Agent mode' }
            Invoke-RestMethod -Method Post ($Fixture + '/pause-local-models') | Out-Null
            Invoke 'ComposerModelButton'
            Find 'Add a model in Settings to start a conversation.' -ByName | Out-Null
            if ((Find 'ComposerModelButton').Current.Name -eq 'fixture-preferred') { throw 'The unavailable model stayed selected' }
            Invoke 'Model settings' -ByName
            Find 'Provider' | Out-Null
            SelectNav 'Chats'
            Invoke-RestMethod -Method Post ($Fixture + '/restore-local-models') | Out-Null
            Find 'fixture-preferred' -ByName | Out-Null
            Invoke 'Search chats' -ByName
            $search = [Windows.Automation.AutomationElement]::FocusedElement
            $blankClear = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, 'Clear text')
            if ($script:window.FindFirst([Windows.Automation.TreeScope]::Descendants, $blankClear)) { throw 'An empty field shows a clear button' }
            $searchValue = $search.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
            $searchValue.SetValue('fixture search')
            Invoke 'Clear text' -ByName
            if ($searchValue.Current.Value -ne '') { throw 'The clear button did not clear the search field' }
            SelectNav 'Settings'
            SelectSettingsCategory 'Models'
            SelectChoice 'Provider' 'Ollama'
            (Find 'fixture-first' -ByName).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
            CloseApp
            Invoke-RestMethod -Method Post ($Fixture + '/delay-local-catalog') | Out-Null
            Launch
            Find 'Sign out' -ByName | Out-Null
            if ((Find 'ComposerModelButton').Current.Name -ne 'fixture-preferred') { throw 'The saved local model was not selected at startup' }
            Invoke 'ComposerModelButton'
            if (!(Find 'QuickChatModelPicker').Current.IsEnabled) { throw 'The cached model picker waited for the provider' }
            SelectChoice 'QuickChatModelPicker' 'fixture-first'
            if ((Find 'ComposerModelButton').Current.Name -ne 'fixture-first') { throw 'The cached catalog did not offer another model before the provider responded' }
            Write-Output 'NATIVE_SMOKE_PASS: automatic local model recovery and cached model selection before a slow provider responds'
            return
        }
        if ($env:KRONO_SMOKE_SCOPE -in @('plugins-ui', 'plugins-layout', 'plugins-install-ui')) {
            SelectNav 'Settings'
            SelectSettingsCategory 'Plugins'
            $left = (Find 'PluginPrimary-github').Current.BoundingRectangle
            $right = (Find 'PluginPrimary-vercel').Current.BoundingRectangle
            if ($left.IsEmpty -or $right.IsEmpty -or $right.Left -le $left.Right) { throw 'The plugin catalog did not show two columns' }
            if ($env:KRONO_SMOKE_SCOPE -eq 'plugins-layout') {
                $bounds = @('github','vercel','firebase','notion') | ForEach-Object { (Find ('PluginPrimary-' + $_)).Current.BoundingRectangle.Left }
                if (@($bounds | Sort-Object -Unique).Count -lt 3) { throw 'The catalog did not fit at least three columns in this window' }
                Capture 'plugins-wide.png'
                Write-Output 'NATIVE_SMOKE_PASS: responsive plugin columns'
                return
            }
            $package = Join-Path $ReportDirectory 'native-installed-plugins/33333333-3333-4333-8333-333333333333/github.json'
            if (Test-Path -LiteralPath $package) { throw 'GitHub was installed before Install was clicked' }
            Invoke 'PluginPrimary-github'
            Find 'GitHub installed.' -ByName | Out-Null
            Find 'PluginRemove-github' | Out-Null
            if (!(Test-Path -LiteralPath $package)) { throw 'Installing GitHub did not write its plugin package' }
            $packaged = [IO.File]::ReadAllText($package)
            CloseApp
            [IO.File]::WriteAllText($package, '{"id":"github","previousVersion":true}')
            Launch
            Find 'Sign out' -ByName | Out-Null
            SelectNav 'Settings'
            SelectSettingsCategory 'Plugins'
            Find 'PluginRemove-github' | Out-Null
            if ([IO.File]::ReadAllText($package) -ne $packaged) { throw 'An updated plugin package was not restored at startup' }
            (Find 'PluginRemove-github').SetFocus()
            $removeBounds = WaitForBounds 'PluginRemove-github'
            $badgeBounds = WaitForBounds 'PluginStatus-github'
            $connectBounds = WaitForBounds 'PluginPrimary-github'
            if ($badgeBounds.Top -ge $removeBounds.Bottom -or $badgeBounds.Bottom -le $removeBounds.Top) {
                throw 'The plugin status and remove action are on different rows'
            }
            if ($connectBounds.Left -lt $badgeBounds.Right -or $connectBounds.Top -ge $removeBounds.Bottom -or $connectBounds.Bottom -le $removeBounds.Top) {
                throw 'Connect was not on the same row to the right of the other plugin actions'
            }
            if ($env:KRONO_SMOKE_SCOPE -eq 'plugins-install-ui') {
                Invoke 'PluginPrimary-github'
                Find 'PluginCopyCode-github' | Out-Null
                Start-Sleep -Milliseconds 230
                $copyBounds = WaitForBounds 'PluginCopyCode-github'
                $cancelBounds = WaitForBounds 'PluginPrimary-github'
                $badgeBounds = WaitForBounds 'PluginStatus-github'
                Capture 'native-plugin-device-code.png'
                if ($copyBounds.Left -lt $badgeBounds.Right -or $cancelBounds.Left -lt $copyBounds.Right -or
                    $copyBounds.Top -ge $cancelBounds.Bottom -or $copyBounds.Bottom -le $cancelBounds.Top) {
                    throw "Device action row geometry mismatch. Status: $badgeBounds. Copy: $copyBounds. Cancel: $cancelBounds"
                }
                if (FindOptional 'PluginProgress-github') { throw 'Device-code approval rendered a second row' }
                Invoke 'PluginPrimary-github'
                $deadline = (Get-Date).AddSeconds(8)
                do {
                    Start-Sleep -Milliseconds 100
                    $label = (Find 'PluginPrimary-github').Current.Name
                } while ($label -ne 'Connect' -and (Get-Date) -lt $deadline)
                $copy = FindOptional 'PluginCopyCode-github'
                if ($label -ne 'Connect' -or ($copy -and !$copy.Current.IsOffscreen -and !$copy.Current.BoundingRectangle.IsEmpty)) {
                    throw "Cancelling approval did not restore the card. Primary action: $label"
                }
            }
            SelectChoice 'PluginFilter' 'Installed'
            if (FindOptional 'PluginPrimary-vercel') { throw 'Installed filter shows an uninstalled plugin' }
            SelectChoice 'PluginFilter' 'All'
            if ((Find 'PluginPrimary-github').Current.Name -ne 'Connect') { throw 'GitHub did not offer browser connection after installation' }
            Invoke 'PluginRemove-github'
            Find 'Remove GitHub?' -ByName | Out-Null
            Invoke 'Cancel' -ByName
            if ((Find 'PluginPrimary-github').Current.Name -ne 'Connect') { throw 'Cancelling removal changed the installed plugin' }
            $confirm = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, 'Remove plugin')
            $deadline = (Get-Date).AddSeconds(5)
            do {
                Invoke 'PluginRemove-github'
                Start-Sleep -Milliseconds 200
                $prompt = $script:window.FindFirst([Windows.Automation.TreeScope]::Descendants, $confirm)
            } while (!$prompt -and (Get-Date) -lt $deadline)
            Invoke 'Remove plugin' -ByName
            Find 'GitHub removed.' -ByName | Out-Null
            $deadline = (Get-Date).AddSeconds(5)
            do {
                $action = (Find 'PluginPrimary-github').Current.Name
                if ($action -eq 'Install') { break }
                Start-Sleep -Milliseconds 75
            } while ((Get-Date) -lt $deadline)
            if ($action -ne 'Install') { throw 'Removing GitHub did not restore Install' }
            if (FindOptional 'PluginToken-github') { throw 'GitHub exposed a manual credential field' }
            if (Test-Path -LiteralPath $package) { throw 'Removing GitHub left its plugin package behind' }
            if ($env:KRONO_SMOKE_SCOPE -eq 'plugins-install-ui') {
                SelectChoice 'PluginFilter' 'Not installed'
                Find 'PluginPrimary-github' | Out-Null
                Write-Output 'NATIVE_SMOKE_PASS: real plugin package installation, filtering, and removal'
                return
            }
            Invoke 'PluginPrimary-node'
            Find 'PluginOptions-node' | Out-Null
            if ((Find 'PluginStatus-node').Current.Name -ne 'Installed') { throw 'The local runtime required a cloud connection' }
            Invoke 'PluginPrimary-typescript'
            Find 'PluginRemove-typescript' | Out-Null
            [IO.File]::WriteAllText((Join-Path $ReportDirectory 'package.json'), '{"name":"native-plugin-fixture","scripts":{"test":"node --test"}}')
            UseFixtureModel
            SelectNav 'Chats'
            Invoke 'Projects' -ByName
            Invoke 'New project' -ByName
            SetValue 'ProjectName' 'Plugin fixture project'
            Invoke 'Add folder…' -ByName
            SetValue 'ProjectFolderPath' $ReportDirectory
            Invoke 'Add folder' -ByName
            Find 'Remove folder' -ByName | Out-Null
            Invoke 'Save project' -ByName
            Find 'Edit project' -ByName | Out-Null
            Invoke 'Back to chat' -ByName
            SelectNav 'Settings'
            SelectSettingsCategory 'Instructions'
            Invoke 'Edit global instructions' -ByName
            SetValue 'GlobalInstructions' 'Global plugin fixture instructions'
            Invoke 'Save instructions' -ByName
            Invoke 'Plugin fixture project' -ByName
            SetValue 'ProjectInstructions' 'Project plugin fixture instructions'
            Invoke 'Save instructions' -ByName
            SelectNav 'Chats'
            Invoke 'ChatProjectButton'
            SelectChoice 'ChatProjectSelector' 'Plugin fixture project' -ClosesOwner
            SelectChoice 'Mode' 'agent'
            SelectChoice 'Permissions' 'project'
            SetValue 'Composer' 'NATIVE_PLUGIN_PROOF'
            Invoke 'Send' -ByName
            Find 'Native Node plugin verified.' -ByName | Out-Null
            Write-Output 'NATIVE_SMOKE_PASS: plugin catalog, install/connect/remove, skill guidance and Node package tool through the agent'
            return
        }
        if ($env:KRONO_SMOKE_SCOPE -eq 'dropdown-ui') {
            foreach ($theme in @('light', 'dark', 'halloween')) {
                SelectNav 'Settings'
                SelectSettingsCategory 'Appearance'
                SelectChoice 'Appearance' $theme
                SelectNav 'Chats'
                if ((WaitForBounds 'Mode').Width -ge (WaitForBounds 'Permissions').Width) {
                    throw "Dropdown trigger widths did not reflect their option lengths ($theme)"
                }
                $picker = (Find 'Mode').GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
                $picker.Expand()
                $item = Find 'plan' -ByName
                Start-Sleep -Milliseconds 230
                $row = $item.Current.BoundingRectangle
                $trigger = (Find 'Mode').Current.BoundingRectangle
                Capture ('native-input-dropdown-' + $theme + '.png') -Screen
                $leftInset = $row.Left - $trigger.Left
                $rightInset = $trigger.Right - $row.Right
                if ($row.IsEmpty -or $leftInset -lt 0 -or $rightInset -lt 0 -or $leftInset -gt 12 -or
                    [Math]::Abs($leftInset - $rightInset) -gt 2) { throw "Dropdown geometry mismatch ($theme). Row: $row. Trigger: $trigger" }
                $picker.Collapse()
            }
            $mode = (Find 'Mode').GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
            $mode.Expand()
            Find 'plan' -ByName | Out-Null
            $games = Find 'Games' -ByName
            $bounds = $games.Current.BoundingRectangle
            if (!(New-Object -ComObject WScript.Shell).AppActivate($script:process.Id)) { throw "Could not activate the dropdown test window" }
            [KronoWindowCapture]::SetCursorPos([int]($bounds.Left + $bounds.Width / 2), [int]($bounds.Top + $bounds.Height / 2)) | Out-Null
            [KronoWindowCapture]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero)
            [KronoWindowCapture]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
            Find 'GameSearch' | Out-Null
            Capture 'native-games-library.png'
            SelectNav 'Browser'
            Find 'Search Google or enter an address' -ByName | Out-Null
            Find 'Add new tab' -ByName | Out-Null
            Capture 'native-browser-search.png'
            Invoke 'BrowserMoreOptions'
            Find 'BrowserMenuFind' | Out-Null
            ClickNavigationButton 'Nav-chats'
            WaitForBounds 'Composer' | Out-Null
            Write-Output 'NATIVE_SMOKE_PASS: a single outside click navigates and the browser opens its built-in search page'
            return
        }
        if ($env:KRONO_SMOKE_SCOPE -eq 'navigation-ui') {
            Find '+ New chat' -ByName | Out-Null
            PressEnterOn 'Nav-chats'
            Start-Sleep -Milliseconds 300
            if (FindOptional 'ContextRail') { throw 'Invoking Chats did not close its sidebar' }
            Capture 'closed-chat-sidebar.png'
            PressEnterOn 'Nav-settings'
            Find 'SettingsCategories' | Out-Null
            Capture 'joined-settings-sidebar.png'
            PressEnterOn 'Nav-settings'
            Start-Sleep -Milliseconds 300
            Find 'SettingsCategories' | Out-Null
            SelectSettingsCategory 'Updates'
            PressEnterOn 'Nav-chats'
            Find '+ New chat' -ByName | Out-Null
            Capture 'joined-chat-sidebar.png'
            PressEnterOn 'Nav-settings'
            $categories = Find 'SettingsCategories'
            $selection = $categories.GetCurrentPattern([Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
            if ($selection.Count -ne 1 -or $selection[0].Current.Name -ne 'Account') { throw 'Settings did not reopen on Account' }
            Write-Output 'NATIVE_SMOKE_PASS: chat sidebar toggles, Settings keeps its sidebar and reopens on Account'
            return
        }
        if ($env:KRONO_SMOKE_SCOPE -eq 'tooltip-input-ui') {
            SelectNav 'Scheduled tasks'
            Invoke '+ New task' -ByName
            SelectChoice 'Repeat' 'interval'
            CaptureInputPress (Find 'Repeat every (minutes)' -ByName) 'schedule-number'
            SelectNav 'Browser'
            Find 'Search Google or enter an address' -ByName | Out-Null
            TestTooltipHandoff
            Capture 'tooltip-switch.png' -Screen
            $windowPattern.SetWindowVisualState([Windows.Automation.WindowVisualState]::Normal)
            if (![KronoWindowCapture]::SetWindowPos($script:process.MainWindowHandle, [IntPtr]::Zero, 35, 35, 960, 700, 0x14)) {
                throw 'Could not position the window for the restored tooltip check'
            }
            Start-Sleep -Milliseconds 700
            MoveToNavigationButton 'BrowserToolbarBack'
            if (!(TestToolTip 'Back' 3000)) { throw 'The tooltip did not open in the restored window' }
            Start-Sleep -Milliseconds 750
            if (!(TestToolTip 'Back' 150)) { throw 'The restored-window tooltip did not stay visible' }
            Write-Output 'NATIVE_SMOKE_PASS: delayed first tooltip, immediate switch, and single-line input press captures'
            return
        }
        if ($env:KRONO_SMOKE_SCOPE -eq 'mixed-model-ui') {
            Invoke-RestMethod ($Fixture + '/seed-provider-settings') -Method Post | Out-Null
            SelectNav 'Settings'
            SelectSettingsCategory 'Models'
            SelectChoice 'Provider' 'Ollama'
            Find 'local-fixture-model' -ByName | Out-Null
            SelectConfiguredModel 'local-fixture-model'
            SelectNav 'Settings'
            SelectSettingsCategory 'Models'
            SelectChoice 'Provider' 'OpenAI'
            SetValue 'ProviderKey' 'fixture-provider-key'
            Invoke 'Save key' -ByName
            Find 'gpt-native-fixture-model' -ByName | Out-Null
            SelectNav 'Chats'
            if ((Find 'ComposerModelButton').Current.Name -ne 'local-fixture-model') { throw 'Saving the OpenAI key changed the active chat model' }
            OpenChatModelPicker
            SelectChoice 'Conversationcontext' 'Recent messages'
            $picker = Find 'QuickChatModelPicker'
            $popup = $picker.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
            $popup.Expand()
            $condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,'gpt-native-fixture-model')
            $entry = $script:window.FindAll([Windows.Automation.TreeScope]::Descendants,$condition) |
                Where-Object { $_.Current.ClassName -like '*ComboBoxItem' -and !$_.Current.IsOffscreen } | Select-Object -First 1
            if (!$entry) { throw 'The chat model list omitted the configured OpenAI model while Ollama was selected' }
            ($entry.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)).Select()
            $deadline = (Get-Date).AddSeconds(5)
            while ((Find 'ComposerModelButton').Current.Name -ne 'gpt-native-fixture-model' -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 100 }
            if ((Find 'ComposerModelButton').Current.Name -ne 'gpt-native-fixture-model') { throw 'The chat did not switch to OpenAI' }
            if (!(FindOptional 'QuickChatModelPicker')) { throw 'Selecting a model closed the popover' }
            $context = (Find 'Conversationcontext').GetCurrentPattern([Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
            if ($context.Count -ne 1 -or $context[0].Current.Name -ne 'Recent messages') { throw 'Conversation context did not persist' }
            Invoke 'ComposerModelButton'
            Invoke 'Projects' -ByName
            Invoke 'New project' -ByName
            SetValue 'ProjectName' 'Popover fixture project'
            Invoke 'Save project' -ByName
            Find 'Edit project' -ByName | Out-Null
            Invoke 'Back to chat' -ByName
            Invoke 'ChatProjectButton'
            SelectChoice 'ChatProjectSelector' 'Popover fixture project' -ClosesOwner
            $deadline = (Get-Date).AddSeconds(5)
            while ((Find 'ChatProjectButton').Current.Name -ne 'Popover fixture project' -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 100 }
            if ((Find 'ChatProjectButton').Current.Name -ne 'Popover fixture project') { throw 'The project picker did not select the project' }
            Write-Output 'NATIVE_SMOKE_PASS: single model and context popover, and direct project selection'
            return
        }
        if ($env:KRONO_SMOKE_SCOPE -eq 'models-focus-scroll-ui') {
            SelectNav 'Settings'
            SelectSettingsCategory 'Models'
            SelectChoice 'Provider' 'Anthropic'
            SelectChoice 'Provider' 'OpenAI'
            SetValue 'ProviderKey' 'fixture-provider-key'
            Invoke 'Save key' -ByName
            Find 'gpt-native-fixture-model' -ByName | Out-Null
            Find 'gpt-fixture-only-2023-10-01' -ByName | Out-Null
            foreach ($id in @('gpt-5-mini-2023-11-14', 'gpt-5-mini-healthcare')) {
                $condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,$id)
                if ($script:window.FindFirst([Windows.Automation.TreeScope]::Descendants,$condition)) { throw "Unexpected model: $id" }
            }
            if (!(New-Object -ComObject WScript.Shell).AppActivate($script:process.Id)) { throw 'Could not activate fixture' }
            (Find 'ProviderKey').SetFocus()
            $heading = WaitForBounds 'ModelsHeading'
            [KronoWindowCapture]::SetCursorPos([int]($heading.Left + 120), [int]($heading.Top + 8)) | Out-Null
            if (![KronoWindowCapture]::ClickMouse(2,4,0)) { throw 'Could not click the background' }
            Start-Sleep -Milliseconds 200
            $focused = [Windows.Automation.AutomationElement]::FocusedElement
            if ((Find 'Provider').Current.HasKeyboardFocus -or (Find 'ProviderKey').Current.HasKeyboardFocus -or ($focused -and $focused.Current.AutomationId -in @('Provider','ProviderKey'))) { throw 'Background click left a field focused' }
            $provider = WaitForBounds 'Provider'
            $bar = Find 'KronoPageScrollBar'
            $bounds = $bar.Current.BoundingRectangle
            $range = $bar.GetCurrentPattern([Windows.Automation.RangeValuePattern]::Pattern)
            if ($range.Current.Maximum -le 0) { throw 'Settings fixture did not overflow' }
            if ([KronoWindowCapture]::GetForegroundWindow() -ne $script:process.MainWindowHandle) { throw 'Krono lost focus before the scroll test' }
            [KronoWindowCapture]::SetCursorPos([int]($bounds.Left + $bounds.Width / 2), [int]($bounds.Top + 12)) | Out-Null
            [KronoWindowCapture]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero)
            try {
                Start-Sleep -Milliseconds 80
                [KronoWindowCapture]::SetCursorPos([int]($bounds.Left + $bounds.Width / 2), [int]($bounds.Top + 36)) | Out-Null
                [KronoWindowCapture]::mouse_event(1, 0, 1, 0, [UIntPtr]::Zero)
                Start-Sleep -Milliseconds 150
            } finally { [KronoWindowCapture]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero) }
            if ($range.Current.Value -le 0) { Capture 'scrollbar-drag-failed.png'; throw "Dragging the scroll bar did not scroll. Bounds: $bounds" }
            $after = WaitForBounds 'Provider'
            if ([Math]::Abs($provider.Left - $after.Left) -gt 1 -or $after.Top -ge $provider.Top) { throw 'Scroll did not keep the content aligned' }
            Write-Output 'NATIVE_SMOKE_PASS: neutral focus, model aliases and healthcare filtering, overlay scrollbar drag'
            return
        }
        if ($env:KRONO_SMOKE_SCOPE -eq 'title-navigation-ui') {
            SelectNav 'Settings'
            SelectSettingsCategory 'Appearance'
            SelectSettingsCategory 'Updates'
            Invoke 'AppBack'
            Find 'Appearance' | Out-Null
            if (!(New-Object -ComObject WScript.Shell).AppActivate($script:process.Id)) { throw 'Could not activate Krono to test the title bar' }
            $bounds = WaitForBounds 'SettingsCategories'
            [KronoWindowCapture]::SetCursorPos([int]($bounds.Left + 10), [int]($bounds.Top + 10)) | Out-Null
            Capture 'native-title-navigation.png' -Screen
            ClickNavigationButton 'AppBack' -CaptureHover
            Find 'Sign out' -ByName | Out-Null
            ClickNavigationButton 'AppForward' -CaptureHover
            Find 'Appearance' | Out-Null
            if (![KronoWindowCapture]::PressAltArrow($true)) { throw 'Windows did not send Alt+Left' }
            Find 'Sign out' -ByName | Out-Null
            Start-Sleep -Milliseconds 250
            if (![KronoWindowCapture]::PressAltArrow($false)) { throw 'Windows did not send Alt+Right' }
            Find 'Appearance' | Out-Null
            Write-Output 'NATIVE_SMOKE_PASS: title-bar hover when disabled, single hints, pointer clicks, and shortcuts'
            return
        }
        if ($env:KRONO_SMOKE_SCOPE -eq 'visual-ui') {
            if ($env:KRONO_SMOKE_MAXIMIZED -ne '1') {
                $windowPattern.SetWindowVisualState([Windows.Automation.WindowVisualState]::Normal)
                if (![KronoWindowCapture]::SetWindowPos($script:process.MainWindowHandle, [IntPtr]::Zero, 30, 30, 960, 690, 0x14)) { throw 'Could not resize the test window' }
            }
            if ($env:KRONO_SMOKE_THEME -in @('light', 'dark', 'halloween')) {
                SelectNav 'Settings'
                SelectSettingsCategory 'Appearance'
                SelectChoice 'Appearance' $env:KRONO_SMOKE_THEME
                SelectNav 'Chats'
            }
            Capture 'compact-chat.png'
            Invoke 'ComposerModelButton'
            Find 'QuickChatModelPicker' | Out-Null
            Capture 'compact-model.png'
            Invoke 'ComposerModelButton'
            SelectNav 'Chats'
            Invoke 'Projects' -ByName
            Find 'ProjectName' | Out-Null
            Capture 'compact-projects.png'
            SelectNav 'Settings'
            SelectSettingsCategory 'Appearance'
            Capture 'compact-appearance.png'
            SelectNav 'Games'
            OpenGameTile 0
            Capture 'compact-snake.png'
            SelectGame 'Flap'
            Capture 'compact-flap.png'
            SelectGame 'Falling Blocks'
            Capture 'compact-falling-blocks.png'
            Write-Output 'NATIVE_SMOKE_PASS: compact layout captures'
            return
        }
        if ($env:KRONO_SMOKE_SCOPE -in @('settings-ui','appearance-layout')) {
            SelectNav 'Settings'
            SelectSettingsCategory 'Appearance'
            Capture 'native-appearance-typography.png'
            $familyHeight = (Find 'TextFontFamily').Current.BoundingRectangle.Height
            $sizeHeight = (Find 'TextFontSize').Current.BoundingRectangle.Height
            if ([Math]::Abs($familyHeight - $sizeHeight) -gt 3) { throw 'Font family and size fields did not match in height' }
            foreach ($prefix in @('Text', 'Code')) {
                $family = (Find ($prefix + 'FontFamily')).Current.BoundingRectangle
                $size = (Find ($prefix + 'FontSize')).Current.BoundingRectangle
                if ($family.IsEmpty -or $size.IsEmpty -or [Math]::Abs($family.Top - $size.Top) -gt 2 -or $size.Left -lt $family.Right) {
                    throw "$prefix font and size did not share a row"
                }
            }
            if ($env:KRONO_SMOKE_SCOPE -eq 'appearance-layout') {
                Write-Output 'NATIVE_SMOKE_PASS: font family and size fields match in height'
                return
            }
            SelectChoice 'CodeFontFamily' 'Consolas'
            $deadline = (Get-Date).AddSeconds(5)
            do {
                $font = (Invoke-RestMethod ($Fixture + '/font-proof')).codeFamily
                if ($font -eq 'Consolas') { break }
                Start-Sleep -Milliseconds 100
            } while ((Get-Date) -lt $deadline)
            if ($font -ne 'Consolas') { throw 'Choosing a font did not autosave the typography settings' }
            UseFixtureModel
            SelectNav 'Scheduled tasks'
            Invoke '+ New task' -ByName
            SetValue 'ScheduleName' 'Schedule from Enter'
            SetValue 'SchedulePrompt' 'Keyboard submission fixture'
            SelectChoice 'ScheduleProvider' 'OpenAI'
            SelectChoice 'ScheduleModel' 'gpt-native-fixture-model'
            SetValue 'ScheduleFirstRun' ((Get-Date).AddDays(1).ToString('yyyy-MM-dd, HH:mm', [Globalization.CultureInfo]::InvariantCulture))
            PressEnterOn 'ScheduleFirstRun'
            $deadline = (Get-Date).AddSeconds(5)
            do {
                $schedule = Invoke-RestMethod ($Fixture + '/schedule-proof')
                if ($schedule.tasks -contains 'Schedule from Enter') { break }
                Start-Sleep -Milliseconds 100
            } while ((Get-Date) -lt $deadline)
            if ($schedule.tasks -notcontains 'Schedule from Enter' -or @($schedule.runs).Count -ne 0) {
                throw 'Enter did not save the future schedule without starting a run'
            }
            Find 'Edit task' -ByName | Out-Null
            if (FindOptional 'ScheduleName') { throw 'The schedule summary contains the editor' }
            Capture 'native-schedule-summary.png'
            Invoke 'Edit task' -ByName
            if ((Find 'ScheduleName').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -ne 'Schedule from Enter') { throw 'The task editor lost the saved task name' }
            Capture 'native-schedule-editor.png'
            Invoke-RestMethod ($Fixture + '/seed-provider-settings') -Method Post | Out-Null
            SelectNav 'Settings'
            SelectSettingsCategory 'Models'
            SelectChoice 'Provider' 'Ollama'
            $modelBounds = (Find 'ModelCatalogStatus').Current.BoundingRectangle
            if ([Math]::Abs($modelBounds.Left - (Find 'Provider').Current.BoundingRectangle.Left) -gt 2) { throw 'The model selector did not align with the provider field' }
            foreach ($id in @('ProviderConnectionOptions', 'ProviderEndpoint', 'ProviderTools')) {
                if (FindOptional $id) { throw ('Removed model setting is still visible: ' + $id) }
            }
            if (FindOptional 'ProviderKey') { throw 'A loopback Ollama server showed a required key field' }
            Invoke 'Configure optional server token' -ByName
            SetValue 'ProviderKey' 'fixture-placeholder'
            PressEnterOn 'ProviderKey'
            $savedNotice = Find 'Ollama API key saved.' -ByName
            Invoke 'Save key' -ByName
            $errorNotice = Find 'Enter an API key before saving.' -ByName
            if ($savedNotice.Current.AutomationId -ne 'SuccessNotice' -or !(FindOptional 'ErrorNotice')) {
                throw 'The success toast or persistent error was missing'
            }
            Capture 'native-stacked-notices.png'
            $deadline = (Get-Date).AddSeconds(5)
            do {
                $saved = Test-Path -LiteralPath (Join-Path $ReportDirectory 'native-credentials/33333333-3333-4333-8333-333333333333/ollama.bin')
                if ($saved) { break }
                Start-Sleep -Milliseconds 100
            } while ((Get-Date) -lt $deadline)
            if (!$saved) { throw 'Enter did not save the fixture credential' }
            SelectConfiguredModel 'native-keyboard-model'
            SelectNav 'Settings'
            SelectSettingsCategory 'Models'
            Capture 'native-provider-models.png'
            SelectChoice 'Provider' 'OpenAI'
            SelectChoice 'Provider' 'Ollama'
            SelectSettingsCategory 'Instructions'
            TestLiveMarkdown
            SelectNav 'Chats'
            Find 'native-keyboard-model' -ByName | Out-Null
            Write-Output 'NATIVE_SMOKE_PASS: Typography, manual model preference, keyboard credential submission, and Markdown editor'
            return
        }
        if ($env:KRONO_SMOKE_SCOPE -eq 'menus-ui') {
            UseFixtureModel
            SelectNav 'Chats'
            Invoke 'ComposerModelButton'
            Find 'QuickChatModelPicker' | Out-Null
            Capture 'native-model-dialog.png'
            if (!(New-Object -ComObject WScript.Shell).AppActivate($script:process.Id)) { throw "Could not activate the popup for pointer input" }
            $bounds = $script:window.Current.BoundingRectangle
            [KronoWindowCapture]::SetCursorPos([int]($bounds.Left + 35), [int]($bounds.Top + 100)) | Out-Null
            [KronoWindowCapture]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero)
            [KronoWindowCapture]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
            Start-Sleep -Milliseconds 350
            if (FindOptional 'QuickChatModelPicker') { throw 'Clicking outside did not close the inline reasoning panel' }
            Find 'Composer' | Out-Null
            Write-Output 'NATIVE_SMOKE_PASS: clicking outside the inline reasoning panel returns to the composer'
            return
        }
        if ($env:KRONO_SMOKE_SCOPE -eq 'arcade-ui') {
            SelectNav 'Games'
            OpenGameTile 0
            if ((Find 'GameStatus').Current.Name -ne 'Choose a direction to start') { throw 'Snake did not wait for input' }
            Start-Sleep -Milliseconds 400
            if ((Find 'GameStatus').Current.Name -ne 'Choose a direction to start') { throw 'Snake started before input' }
            Capture 'native-snake-ready.png'
            Invoke 'Move right' -ByName
            Find 'Play again' -ByName | Out-Null
            if ((Find 'GameStatus').Current.Name -notmatch '^Game over') { throw 'Snake did not show Game over' }
            Capture 'native-snake-game-over.png'
            Invoke 'Play again' -ByName
            if ((Find 'GameStatus').Current.Name -ne 'Choose a direction to start') { throw 'Snake replay did not reset to its ready state' }
            SelectGame 'Flap'
            Find 'Press Space or Flap to start' -ByName | Out-Null
            Capture 'native-flap-ready.png'
            Invoke 'ArcadeAction'
            Find 'Play again' -ByName | Out-Null
            if ((Find 'GameStatus').Current.Name -notmatch '^(Flight ended|Wing clipped)') { throw 'Flap did not show the collision result' }
            Invoke 'Play again' -ByName
            Find 'Press Space or Flap to start' -ByName | Out-Null
            Write-Output 'NATIVE_SMOKE_PASS: Snake and Flap starting states, game over and replay'
            return
        }
        if ($env:KRONO_SMOKE_SCOPE -eq 'workspace-ui') {
            TestWorkspaceInputs
            Write-Output 'NATIVE_SMOKE_PASS: terminal, browser start page, history, address navigation, and Enter submission'
            return
        }
        SelectNav 'Settings'
        SelectSettingsCategory 'Models'
        SelectChoice 'Provider' 'OpenAI'
        SetValue 'ProviderKey' 'fixture-provider-key'
        Invoke 'Save key' -ByName
        Find 'gpt-native-fixture-model' -ByName | Out-Null
        SelectConfiguredModel 'gpt-native-fixture-model'
        $heading = Find 'What would you like to work on?' -ByName
        $before = $heading.Current.BoundingRectangle.Top
        $hebrew = -join (0x05E9, 0x05DC, 0x05D5, 0x05DD | ForEach-Object { [char]$_ })
        $rtlLine = "$hebrew Node.js"
        $ltrLine = "Open package.json $hebrew"
        $bidiCases = @(
            @{ Text = $rtlLine; Anchor = $hebrew; RightToLeft = $true }
            @{ Text = $ltrLine; Anchor = 'Open'; RightToLeft = $false }
        )
        $readTokenBounds = {
            param($document, [string]$line, [string]$token)
            $character = [Windows.Automation.Text.TextUnit]::Character
            $end = [Windows.Automation.Text.TextPatternRangeEndpoint]::End
            $start = [Windows.Automation.Text.TextPatternRangeEndpoint]::Start
            $range = $document.Clone()
            $range.MoveEndpointByRange($end, $range, $start)
            $offset = $line.IndexOf($token, [StringComparison]::Ordinal)
            if ($offset -lt 0) { return }
            # Measure inside the leading word. RichEdit UIA can omit bounds for
            # the opposite-direction run even when it is visibly rendered.
            $probe = [int][Math]::Floor($token.Length / 2)
            $offset += $probe
            if ($offset -gt 0 -and $range.MoveEndpointByUnit($start, $character, $offset) -ne $offset) { return }
            if ($range.MoveEndpointByUnit($end, $character, 1) -ne 1) { return }
            if ($range.GetText(-1) -cne $token.Substring($probe, 1)) { return }
            $range.GetBoundingRectangles()
        }
        foreach ($bidiCase in $bidiCases) {
            SetValue 'Composer' $bidiCase.Text
            $deadline = (Get-Date).AddSeconds(3)
            do {
                $editor = Find 'Composer'
                $range = $editor.GetCurrentPattern([Windows.Automation.TextPattern]::Pattern).DocumentRange
                $anchorBounds = @(& $readTokenBounds $range $bidiCase.Text $bidiCase.Anchor)
                $bounds = $editor.Current.BoundingRectangle
                $midpoint = $bounds.Left + $bounds.Width / 2
                $ordered = $range.GetText(-1).TrimEnd("`r", "`n") -ceq $bidiCase.Text -and $anchorBounds.Count -gt 0 -and
                    (($anchorBounds[0].Left -gt $midpoint) -eq $bidiCase.RightToLeft)
                if (!$ordered) { Start-Sleep -Milliseconds 50 }
            } until ($ordered -or (Get-Date) -ge $deadline)
            if (!$ordered) { throw "Mixed paragraph alignment mismatch for '$($bidiCase.Text)' (anchor: $anchorBounds, editor: $bounds)" }
        }
        SetValue 'Composer' "$rtlLine`r`n$ltrLine"
        $mixedRange = (Find 'Composer').GetCurrentPattern([Windows.Automation.TextPattern]::Pattern).DocumentRange
        $mixedText = ($mixedRange.GetText(-1) -replace '\r\n?', "`n").TrimEnd("`n")
        if ($mixedText -cne "$rtlLine`n$ltrLine") { throw 'The composer changed the logical order of the mixed text' }
        SetValue 'Composer' ''
        $attachment = Join-Path $ReportDirectory 'data.txt'
        [IO.File]::WriteAllText($attachment, ('Attachment regression fixture' * 4000))
        Invoke 'Attach files…' -ByName
        SetValue 'AttachmentPath' $attachment
        InvokeAttachmentPath
        Find 'Remove data.txt' -ByName | Out-Null
        Find 'Plain text' -ByName | Out-Null
        if (FindOptional 'AttachmentScrollBar') { throw 'An attachment that fits displayed a scrollbar' }
        if ([Math]::Abs((Find 'What would you like to work on?' -ByName).Current.BoundingRectangle.Top - $before) -gt 1) {
            throw 'Attaching a file moved the welcome title'
        }
        $imagePath = Join-Path $ReportDirectory 'a.png'
        $image = [Drawing.Bitmap]::new(30,20)
        $image.SetPixel(8,8,[Drawing.Color]::Red)
        try { $image.Save($imagePath,[Drawing.Imaging.ImageFormat]::Png) } finally { $image.Dispose() }
        $secondImage = Join-Path $ReportDirectory 'b.png'
        Copy-Item -LiteralPath $imagePath -Destination $secondImage
        $pdf = Join-Path $ReportDirectory 'doc.pdf'
        [IO.File]::WriteAllText($pdf, '%PDF-1.7')
        Invoke 'Attach files…' -ByName
        SetValue 'AttachmentPath' (@($imagePath, $secondImage, $pdf) -join [Environment]::NewLine)
        InvokeAttachmentPath
        $previews = @((Find 'AttachmentImagePreview'), (Find 'AttachmentImagePreview2'))
        $imageRemovers = @((Find 'Remove a.png' -ByName), (Find 'Remove b.png' -ByName))
        $centerY = {
            param($element)
            $bounds = $element.Current.BoundingRectangle
            $bounds.Top + $bounds.Height / 2
        }
        $rowCenter = & $centerY $previews[0]
        for ($index = 0; $index -lt $previews.Count; $index++) {
            $previewCenter = & $centerY $previews[$index]
            $removeCenter = & $centerY $imageRemovers[$index]
            if ([Math]::Abs($previewCenter - $removeCenter) -gt 1 -or [Math]::Abs($rowCenter - $removeCenter) -gt 1) {
                throw 'An image remove button is off the preview centerline'
            }
        }
        foreach ($file in @(@('data.txt', 'Plain text'), @('doc.pdf', 'PDF document'))) {
            $nameBounds = (Find $file[0] -ByName).Current.BoundingRectangle
            $typeBounds = (Find $file[1] -ByName).Current.BoundingRectangle
            $removeCenter = & $centerY (Find "Remove $($file[0])" -ByName)
            if ([Math]::Abs(($nameBounds.Top + $typeBounds.Bottom) / 2 - $removeCenter) -gt 1 -or
                [Math]::Abs($rowCenter - $removeCenter) -gt 1) {
                throw "Remove button center mismatch for $($file[0])"
            }
        }
        if ([Math]::Abs((Find 'What would you like to work on?' -ByName).Current.BoundingRectangle.Top - $before) -gt 1) {
            throw 'Attaching an image moved the welcome title'
        }
        Capture 'native-attachment-preview.png'
        Invoke 'Remove a.png' -ByName
        Invoke 'Remove b.png' -ByName
        Invoke 'Remove doc.pdf' -ByName
        Invoke 'Remove data.txt' -ByName
        SelectNav 'Settings'
        SelectSettingsCategory 'Conversations'
        SelectChoice 'Newprojectmode' 'plan'
        SelectChoice 'Newprojectpermissions' 'project'
        SelectChoice 'Newprojectpermissions' 'full' -ClosesOwner
        Find 'Enable full access for new projects?' -ByName | Out-Null
        Invoke 'Cancel' -ByName
        $selectedPermission = (Find 'Newprojectpermissions').GetCurrentPattern([Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
        if ($selectedPermission.Count -ne 1 -or $selectedPermission[0].Current.Name -ne 'project') { throw 'Cancelling Full access changed the new-project default' }
        SelectNav 'Chats'
        Invoke 'Projects' -ByName
        Invoke 'New project' -ByName
        SetValue 'ProjectName' 'Default options project'
        Invoke 'Save project' -ByName
        Find 'Edit project' -ByName | Out-Null
        Invoke 'Back to chat' -ByName
        Invoke 'ChatProjectButton'
        SelectChoice 'ChatProjectSelector' 'Default options project' -ClosesOwner
        foreach ($expected in @(@('Mode','plan'), @('Permissions','project'))) {
            $chosen = (Find $expected[0]).GetCurrentPattern([Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
            if ($chosen.Count -ne 1 -or $chosen[0].Current.Name -ne $expected[1]) { throw "Project did not apply $($expected[0]) default" }
        }
        if ($env:KRONO_SMOKE_CAPTURE_DESKTOP -eq '1') {
            SelectChoice 'Mode' 'agent'
            SelectChoice 'Permissions' 'ask'
            SetValue 'Composer' 'NATIVE_SCREENSHOT_PROOF'
            Invoke 'Send' -ByName
            Invoke 'Allow once' -ByName
            WaitForRenderedReply 'Native screenshot saved and received.'
        }
        $overflowFiles = @(1..16 | ForEach-Object {
            $file = Join-Path $ReportDirectory ("overflow-attachment-{0:D2}.txt" -f $_)
            [IO.File]::WriteAllText($file, 'Attachment overflow fixture')
            $file
        })
        Invoke 'Attach files…' -ByName
        SetValue 'AttachmentPath' ($overflowFiles -join [Environment]::NewLine)
        InvokeAttachmentPath
        $viewport = Find 'AttachmentScrollViewport'
        $bar = Find 'AttachmentScrollBar'
        $barBounds = WaitForBounds 'AttachmentScrollBar'
        $viewportBounds = $viewport.Current.BoundingRectangle
        $dpiScale = [KronoWindowCapture]::GetDpiForWindow($script:process.MainWindowHandle) / 96.0
        if ($barBounds.Height -gt [Math]::Ceiling(14 * $dpiScale) -or [Math]::Abs($barBounds.Bottom - $viewportBounds.Bottom) -gt 1) {
            throw "Attachment scrollbar exceeds the viewport height ($barBounds vs $viewportBounds)"
        }
        $scrollPattern = $viewport.GetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern)
        $range = $bar.GetCurrentPattern([Windows.Automation.RangeValuePattern]::Pattern)
        $range.SetValue($range.Current.Maximum)
        $deadline = (Get-Date).AddSeconds(5)
        while ($scrollPattern.Current.HorizontalScrollPercent -lt 99 -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 50 }
        if ($scrollPattern.Current.HorizontalScrollPercent -lt 99) { throw 'Attachment scrollbar could not reach the last file' }
        if ([KronoWindowCapture]::GetForegroundWindow() -ne $script:process.MainWindowHandle -and
            !(New-Object -ComObject WScript.Shell).AppActivate($script:process.Id)) { throw 'Could not activate the window for scrollbar dragging' }
        $x = $barBounds.Right - 8
        $y = $barBounds.Top + $barBounds.Height / 2
        [KronoWindowCapture]::SetCursorPos([int]$x, [int]$y) | Out-Null
        Start-Sleep -Milliseconds 100
        [KronoWindowCapture]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero)
        try {
            foreach ($fraction in @(0.1, 0.3, 0.6, 1.0)) {
                Start-Sleep -Milliseconds 60
                [KronoWindowCapture]::SetCursorPos([int]($x + ($barBounds.Left + 3 - $x) * $fraction), [int]$y) | Out-Null
                [KronoWindowCapture]::mouse_event(1, 1, 0, 0, [UIntPtr]::Zero)
            }
            Start-Sleep -Milliseconds 120
        } finally { [KronoWindowCapture]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero) }
        $deadline = (Get-Date).AddSeconds(5)
        while ($scrollPattern.Current.HorizontalScrollPercent -gt 1 -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 50 }
        if ($scrollPattern.Current.HorizontalScrollPercent -gt 1) { throw 'Dragging the attachment scrollbar did not scroll back to the first file' }
        Invoke '+ New chat' -ByName
        Invoke 'Attach files…' -ByName
        SetValue 'AttachmentPath' (@($attachment, $imagePath) -join [Environment]::NewLine)
        InvokeAttachmentPath
        Find 'Remove data.txt' -ByName | Out-Null
        SelectChoice 'Mode' 'chat'
        SetValue 'Composer' 'Use the selected fixture file'
        Invoke 'Send' -ByName
        WaitForRenderedReply 'Native attachment fixture result.'
        Find 'SentAttachmentScrollViewport' | Out-Null
        if (![KronoWindowCapture]::HasHalfScreenMinimumWidth($script:process.MainWindowHandle)) { throw 'Window minimum width is not half the display' }
        Add-Type -AssemblyName System.Windows.Forms
        $clipboardBefore = [Windows.Forms.Clipboard]::GetDataObject()
        try {
            Invoke 'Copy message' -ByName
            $deadline = (Get-Date).AddSeconds(2)
            do {
                $copied = Get-Clipboard -Raw
                if ($copied -ceq 'Use the selected fixture file') { break }
                Start-Sleep -Milliseconds 80
            } while ((Get-Date) -lt $deadline)
            if ($copied -cne 'Use the selected fixture file') { throw 'Copy message did not copy the visible sent text' }
        } finally {
            if ($clipboardBefore) { [Windows.Forms.Clipboard]::SetDataObject($clipboardBefore, $true) }
            else { [Windows.Forms.Clipboard]::Clear() }
        }
        if (!$env:GITHUB_ACTIONS) {
            $reply = (Find 'CompletedResponseBody').GetCurrentPattern([Windows.Automation.TextPattern]::Pattern)
            $target = (Find 'CompletedResponseBody').Current.BoundingRectangle
            $shell = New-Object -ComObject WScript.Shell
            if (!$shell.AppActivate($script:process.Id)) { throw 'Could not activate the window for text selection' }
            $y = [int]($target.Top + [Math]::Min(14, $target.Height / 2))
            [KronoWindowCapture]::SetPhysicalCursorPos([int]($target.Left + 1), $y) | Out-Null
            Start-Sleep -Milliseconds 100
            [KronoWindowCapture]::MouseStep(2, 0) | Out-Null
            try {
                Start-Sleep -Milliseconds 100
                foreach ($step in 1..12) {
                    if (![KronoWindowCapture]::MouseStep(1, 0, 12)) { throw 'Could not drag across response text' }
                    Start-Sleep -Milliseconds 20
                }
                Start-Sleep -Milliseconds 150
            } finally { [KronoWindowCapture]::MouseStep(4, 0) | Out-Null }
            if ($reply.GetSelection()[0].GetText(-1) -notlike '*attachment*') {
                Capture 'failed-text-selection.png' -Screen
                throw "Could not select read-only response text with the pointer at $target"
            }
        }
        Find 'SentAttachmentImagePreview' | Out-Null
        Find 'data.txt' -ByName | Out-Null
        if (FindOptional 'MarkdownCodeBox') { throw 'Sent text attachment appeared as a code block in the message' }
        SelectNav 'Settings'
        SelectNav 'Chats'
        Find 'SentAttachmentImagePreview' | Out-Null
        Write-Output 'NATIVE_SMOKE_PASS: image preview, typed file card, slim attachment scrollbar, and new-project defaults'
        return
    }
    Capture 'native-login.png'
    SetValue 'EmailInput' 'pending-fixture@example.com'
    SetValue 'PasswordInput' 'fixture-password'
    PressEnterOn 'PasswordInput'
    Find 'Check your email' -ByName | Out-Null
    Invoke 'ResendConfirmationButton'
    Find 'A new confirmation email was requested.' -ByName | Out-Null
    Invoke 'BackToLoginButton'
    SetValue 'PasswordInput' 'fixture-password'
    function AuthFormHeight([string]$title, [string]$footer) {
        $heading = Find $title -ByName
        $button = Find $footer
        $deadline = (Get-Date).AddSeconds(5)
        do {
            $top = $heading.Current.BoundingRectangle
            $bottom = $button.Current.BoundingRectangle
            if (!$top.IsEmpty -and !$bottom.IsEmpty -and $bottom.Bottom -gt $top.Top) {
                return ($bottom.Bottom - $top.Top)
            }
            Start-Sleep -Milliseconds 50
        } while ((Get-Date) -lt $deadline)
        throw "No rendered bounds for $title"
    }
    $signInHeight = AuthFormHeight 'Welcome to Krono' 'RegisterButton'
    Invoke 'RegisterButton'
    Find 'Create your account' -ByName | Out-Null
    $signupHeight = AuthFormHeight 'Create your account' 'BackToSignInButton'
    if ($signInHeight -le 0 -or [Math]::Abs($signInHeight - $signupHeight) -gt 1) {
        throw "Authentication card heights differ: $signInHeight px for sign-in, $signupHeight px for signup"
    }
    Invoke 'CreateAccountButton'
    Capture 'native-auth-busy.png'
    Find 'We sent a confirmation link to:' -ByName | Out-Null
    Capture 'native-email-confirmation.png'
    Invoke-RestMethod -Method Post ($Fixture + '/confirm-signup') | Out-Null
    Find 'Sign out' -ByName | Out-Null
    Invoke '+ New chat' -ByName
    Find 'Send' -ByName | Out-Null
    if (FindOptional 'OpenSideChatButton') { throw 'Side chat was offered before a conversation existed' }
    Find 'Composer' | Out-Null
    SelectNav 'Chats'
    Invoke 'Projects' -ByName
    Find 'No projects created.' -ByName | Out-Null
    Invoke 'New project' -ByName
    SetValue 'ProjectName' 'Native fixture project'
    Invoke 'Add folder…' -ByName
    SetValue 'ProjectFolderPath' $ReportDirectory
    Invoke 'Add folder' -ByName
    Find 'Remove folder' -ByName | Out-Null
    Invoke 'Save project' -ByName
    Find 'Edit project' -ByName | Out-Null
    $savedFolder = (Invoke-RestMethod ($Fixture + '/project-folder-proof')).path
    if (!$savedFolder -or (Split-Path $savedFolder -Leaf) -ne (Split-Path $ReportDirectory -Leaf)) {
        throw "Project folder was not saved: $savedFolder"
    }
    Invoke 'New project' -ByName
    SetValue 'ProjectName' 'Original fixture project'
    Invoke 'Save project' -ByName
    Invoke-RestMethod -Method Post ($Fixture + '/seed-memory') | Out-Null
    SelectNav 'Settings'
    SelectSettingsCategory 'Appearance'
    $settingsBounds = WaitForBounds 'SettingsCategories'
    if (!(New-Object -ComObject WScript.Shell).AppActivate($script:process.Id)) { throw 'Could not activate the navigation test window' }
    Start-Sleep -Milliseconds 350
    if ([KronoWindowCapture]::GetForegroundWindow() -ne $script:process.MainWindowHandle) { throw 'The navigation test window is not foreground' }
    [KronoWindowCapture]::SetCursorPos([int]($settingsBounds.Left + 10), [int]($settingsBounds.Top + 10)) | Out-Null
    if (![KronoWindowCapture]::PressSideButton(1)) { throw 'Windows did not inject the back mouse button' }
    Start-Sleep -Milliseconds 350
    $settingsList = FindOptional 'SettingsCategories'
    $category = if ($settingsList) { $settingsList.GetCurrentPattern([Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()[0].Current.Name }
    if ($category -ne 'Account') {
        $faults = Join-Path $ReportDirectory 'native-errors.log'
        if (Test-Path $faults) { Get-Content -LiteralPath $faults -Tail 12 | Write-Output }
        throw ('The back mouse button did not navigate exactly one step. Settings category: ' + $category)
    }
    ClickNavigationButton 'AppBack'
    Find 'New project' -ByName | Out-Null
    ClickNavigationButton 'AppForward'
    Find 'SettingsCategories' | Out-Null
    if (![KronoWindowCapture]::PressSideButton(2)) { throw 'Windows did not inject the forward mouse button' }
    Find 'Appearance' | Out-Null
    function HoverNavigationHint([string]$Button, [string]$Hint) {
        $buttonBounds = WaitForBounds $Button
        if (![KronoWindowCapture]::SetCursorPos([int]($buttonBounds.Left + $buttonBounds.Width / 2), [int]($buttonBounds.Top + $buttonBounds.Height / 2))) {
            throw "Could not hover $Button"
        }
        [KronoWindowCapture]::mouse_event(1, 1, 0, 0, [UIntPtr]::Zero)
        $condition = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, $Hint)
        $deadline = (Get-Date).AddSeconds(4)
        do {
            if ($script:window.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)) { return }
            Start-Sleep -Milliseconds 100
        } while ((Get-Date) -lt $deadline)
        throw "Could not see $Hint while hovering $Button"
    }
    HoverNavigationHint 'AppBack' 'Go back (Alt+Left)'
    HoverNavigationHint 'AppForward' 'Go forward (Alt+Right)'
    foreach ($appearance in @('dark','halloween','light','system')) {
        SelectChoice 'Appearance' $appearance
        if ($appearance -eq 'system') { continue }
        Capture ('native-theme-' + $appearance + '.png')
        $popup = (Find 'Appearance').GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
        $popup.Expand()
        Find 'system' -ByName | Out-Null
        Capture ('native-dropdown-' + $appearance + '.png')
        $popup.Collapse()
    }
    UseFixtureModel
    SelectNav 'Chats'
    OpenChatModelPicker
    if ($env:KRONO_SMOKE_SCOPE -eq 'account-ui') { Capture 'native-model-dialog.png' }
    SelectChoice 'Conversationcontext' 'Recent messages'
    Invoke 'ComposerModelButton'
    Find 'gpt-native-fixture-model' -ByName | Out-Null
    SelectChoice 'Mode' 'chat'
    SetValue 'Composer' 'Native test message'
    Invoke 'Send' -ByName
    $deadline = (Get-Date).AddSeconds(15)
    do { Start-Sleep -Milliseconds 300; $assertions = Invoke-RestMethod ($Fixture + '/assertions') } while ($assertions.completions -lt 1 -and (Get-Date) -lt $deadline)
    if (!$assertions.chatHasNoTools) { throw 'Native chat did not reach provider with tools omitted' }
    if (FindOptional 'OpenSideChatButton') { throw 'Side chat still occupies the composer toolbar' }
    if (!$assertions.globalOnly) { throw 'Native unassigned chat memory scope is incorrect' }
    Start-Sleep -Milliseconds 500
    Invoke 'Chat actions' -ByName
    Invoke 'Delete chat' -ByName
    Find 'Delete this chat?' -ByName | Out-Null
    Invoke 'Cancel' -ByName
    Invoke 'ChatProjectButton'
    SelectChoice 'ChatProjectSelector' 'Original fixture project' -ClosesOwner
    function WaitForChatProject([string]$expected) {
        $deadline = (Get-Date).AddSeconds(10)
        do {
            if ((Invoke-RestMethod ($Fixture + '/chat-project-proof')).project -eq $expected) { return }
            Start-Sleep -Milliseconds 150
        } while ((Get-Date) -lt $deadline)
        throw "The chat move to $expected was not saved"
    }
    WaitForChatProject 'Original fixture project'
    Invoke 'ChatProjectButton'
    Capture 'native-move-current-project.png'
    SelectChoice 'ChatProjectSelector' 'Native fixture project' -ClosesOwner
    WaitForChatProject 'Native fixture project'
    if ($env:KRONO_SMOKE_SCOPE -eq 'account-ui') {
        SelectConfiguredModel 'gpt-5-mini'
        Invoke 'ComposerModelButton'
        $effort = (Find 'Reasoning effort' -ByName).GetCurrentPattern([Windows.Automation.RangeValuePattern]::Pattern)
        $effort.SetValue($effort.Current.Maximum)
        Invoke 'ComposerModelButton'
        Invoke-RestMethod -Method Post ($Fixture + '/seed-chat-history') | Out-Null
        SetValue 'Composer' 'Verify the selected reasoning effort'
        Invoke 'Send' -ByName
        $deadline = (Get-Date).AddSeconds(10)
        do {
            $reasoningProof = Invoke-RestMethod ($Fixture + '/reasoning-proof')
            if ($reasoningProof.accepted) { break }
            Start-Sleep -Milliseconds 150
        } while ((Get-Date) -lt $deadline)
        if (!$reasoningProof.accepted) { throw 'The selected model and reasoning effort did not reach the provider' }
        if ($reasoningProof.history.Count -ne 20 -or $reasoningProof.history[0] -ne 'Fixture history message 5' -or $reasoningProof.history[18] -ne 'Fixture history message 23' -or $reasoningProof.history[19] -ne 'Verify the selected reasoning effort') {
            throw 'Recent messages did not send exactly the latest 20 history entries in order'
        }
        Write-Output 'NATIVE_SMOKE_PASS: authentication, settings themes, chat model selection, and project moves'
        return
    }
    SelectChoice 'Mode' 'agent'
    SetValue 'Composer' 'Write the fixture file with approval'
    Invoke 'Send' -ByName
    Find 'Allow once' -ByName | Out-Null
    if (Test-Path -LiteralPath (Join-Path $ReportDirectory 'native-tool-proof.txt')) { throw 'File was written before approval' }
    Invoke 'Allow once' -ByName
    $deadline = (Get-Date).AddSeconds(10)
    do { Start-Sleep -Milliseconds 200; $assertions = Invoke-RestMethod ($Fixture + '/assertions') } while (!$assertions.toolWrite -and (Get-Date) -lt $deadline)
    if (!$assertions.toolWrite) { throw 'Approved native action did not write its file' }
    if (!$assertions.projectScope) { throw 'Native project chat did not receive its project memory' }
    (Find 'Composer').SetFocus()
    Start-Sleep -Milliseconds 300
    Capture 'native-workspace.png'
    $deadline = (Get-Date).AddSeconds(10)
    while (!(Find 'Send' -ByName).Current.IsEnabled -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 100 }
    SetValue 'Composer' 'NATIVE_COMMAND_PROOF'
    Invoke 'Send' -ByName
    Find 'Allow once' -ByName | Out-Null
    if (Test-Path -LiteralPath (Join-Path $ReportDirectory 'native-command-proof.txt')) { throw 'Agent command ran before approval' }
    Invoke 'Review details' -ByName
    $details = (Find 'ToolApprovalDetails').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
    if ($details -notmatch '6\*7') { throw 'Command approval did not show its full script' }
    Capture 'native-command-approval.png'
    Invoke 'Close details' -ByName
    Invoke 'Allow once' -ByName
    $deadline = (Get-Date).AddSeconds(15)
    do { Start-Sleep -Milliseconds 100; $assertions = Invoke-RestMethod ($Fixture + '/assertions') } while (!$assertions.commandRan -and (Get-Date) -lt $deadline)
    if (!$assertions.commandRan) { throw 'Approved agent command did not write its marker and return 42 to the model' }
    $work = (Find 'Work details' -ByName).GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
    if ($work.Current.ExpandCollapseState -ne [Windows.Automation.ExpandCollapseState]::Collapsed) { throw 'Agent work did not collapse on completion' }
    $work.Expand()
    if ($work.Current.ExpandCollapseState -ne [Windows.Automation.ExpandCollapseState]::Expanded) { throw 'Completed work could not be reopened' }
    $work.Collapse()
    Invoke-RestMethod ($Fixture + '/seed-provider-settings') -Method Post | Out-Null
    SelectNav 'Settings'
    SelectSettingsCategory 'Models'
    SelectChoice 'Provider' 'Ollama'
    Invoke 'Configure optional server token' -ByName
    (Find 'Show password' -ByName).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
    $editor = Find 'ProviderKeyRevealed'
    $deadline = (Get-Date).AddSeconds(3)
    while (!$editor.Current.HasKeyboardFocus -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 50 }
    if (!$editor.Current.HasKeyboardFocus) { throw 'Revealing the API key did not focus its text editor' }
    (Find 'Hide password' -ByName).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
    SetValue 'ProviderKey' 'fixture-local-placeholder'
    if (!(New-Object -ComObject WScript.Shell).AppActivate($script:process.Id)) { throw 'Could not activate the focus test window' }
    (Find 'ProviderKey').SetFocus()
    $outside = WaitForBounds 'ModelsHeading'
    [KronoWindowCapture]::SetCursorPos([int]($outside.Left + $outside.Width / 2), [int]($outside.Top + $outside.Height / 2)) | Out-Null
    [KronoWindowCapture]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero)
    [KronoWindowCapture]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds 200
    $focused = [Windows.Automation.AutomationElement]::FocusedElement.Current
    if ($focused.ControlType -eq [Windows.Automation.ControlType]::Edit) {
        throw ('Clicking outside the provider key left an editor focused: ' + $focused.AutomationId)
    }
    Invoke 'Save key' -ByName
    Start-Sleep -Milliseconds 500
    SelectConfiguredModel 'local-fixture-model'
    Capture 'native-local-model.png'
    SelectNav 'Chats'
    SetValue 'Composer' 'Reply using the local endpoint, without tools'
    Invoke 'Send' -ByName
    $deadline = (Get-Date).AddSeconds(10)
    do { Start-Sleep -Milliseconds 200; $assertions = Invoke-RestMethod ($Fixture + '/assertions') } while (!$assertions.localNoTools -and (Get-Date) -lt $deadline)
    if (!$assertions.localNoTools -or !$assertions.localKeyIsolated) { throw 'Native local endpoint failed tool omission or credential isolation' }
    $deadline = (Get-Date).AddSeconds(10)
    do {
        Start-Sleep -Milliseconds 200
        $reply = $script:window.FindAll([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.Condition]::TrueCondition) | Where-Object { $_.Current.Name.Trim() -eq 'Native local endpoint reply.' }
    } while (!$reply -and (Get-Date) -lt $deadline)
    if (!$reply) { throw 'Local endpoint response was not rendered in the native transcript' }
    $deadline = (Get-Date).AddSeconds(5)
    do { Start-Sleep -Milliseconds 100; $storedReply = (Invoke-RestMethod ($Fixture + '/local-reply-proof')).count } while ($storedReply -ne 1 -and (Get-Date) -lt $deadline)
    if ($storedReply -ne 1) { throw 'Final streamed fragments were not persisted together' }
    SelectNav 'Settings'
    SelectSettingsCategory 'Models'
    SelectConfiguredModel 'basic-fixture-model'
    SelectNav 'Chats'
    SetValue 'Composer' 'Native manual model B without tool support'
    Invoke 'Send' -ByName
    $deadline = (Get-Date).AddSeconds(10)
    do { Start-Sleep -Milliseconds 100; $assertions = Invoke-RestMethod ($Fixture + '/assertions') } while ((!$assertions.localModelBNoTools -or !(Find 'Send' -ByName).Current.IsEnabled) -and (Get-Date) -lt $deadline)
    if (!$assertions.localModelBNoTools) { throw 'Model B received tools despite its disabled capability' }
    SelectNav 'Settings'
    SelectSettingsCategory 'Models'
    SelectConfiguredModel 'gpt-native-fixture-model'
    foreach ($cloudProfile in @(@{Id='azure';Name='Azure OpenAI'},@{Id='xai';Name='xAI'},@{Id='groq';Name='Groq'},@{Id='mistral';Name='Mistral'},@{Id='openrouter';Name='OpenRouter'})) {
        SelectNav 'Settings'
        SelectSettingsCategory 'Models'
        SelectChoice 'Provider' $cloudProfile.Name
        SetValue 'ProviderKey' ('fixture-' + $cloudProfile.Id + '-key')
        Invoke 'Save key' -ByName
        Start-Sleep -Milliseconds 300
        SelectConfiguredModel ($cloudProfile.Id + '-fixture')
        SelectNav 'Chats'
        SelectChoice 'Mode' 'chat'
        SetValue 'Composer' ('Native cloud profile ' + $cloudProfile.Id)
        Invoke 'Send' -ByName
        $deadline = (Get-Date).AddSeconds(10)
        do { Start-Sleep -Milliseconds 100; $cloudProof = Invoke-RestMethod ($Fixture + '/cloud-proof') } while (($cloudProof.accepted -notcontains $cloudProfile.Id -or !(Find 'Send' -ByName).Current.IsEnabled) -and (Get-Date) -lt $deadline)
        if ($cloudProof.accepted -notcontains $cloudProfile.Id) { throw ('Native cloud profile did not authenticate/stream: ' + $cloudProfile.Id) }
    }
    SelectNav 'Settings'
    SelectSettingsCategory 'Models'
    SelectChoice 'Provider' 'OpenAI'
    SelectConfiguredModel 'gpt-native-fixture-model'
    SelectChoice 'Mode' 'chat'
    SetValue 'Composer' 'NATIVE_PARENT_WAIT'
    Invoke 'Send' -ByName
    $deadline = (Get-Date).AddSeconds(10)
    do { Start-Sleep -Milliseconds 100; $proof = Invoke-RestMethod ($Fixture + '/side-proof') } while (!$proof.parentHeld -and (Get-Date) -lt $deadline)
    if (!$proof.parentHeld) { throw 'Parent fixture stream did not start' }
    $stopButton = Find 'Stop' -ByName
    if (!$stopButton.Current.IsEnabled) { throw 'Empty composer did not offer Stop during a run' }
    SetValue 'Composer' 'Draft during the current run'
    $sendButton = Find 'Send' -ByName
    if ($sendButton.Current.IsEnabled) { throw 'Typing during a run enabled a second send' }
    if (($sendButton.GetRuntimeId() -join ',') -ne ($stopButton.GetRuntimeId() -join ',')) { throw 'Send and Stop used different controls' }
    SetValue 'Composer' ''
    Find 'Stop' -ByName | Out-Null
    OpenSideChatFromMenu
    Find 'SideComposer' | Out-Null
    $proof = Invoke-RestMethod ($Fixture + '/side-proof')
    if (!$proof.snapshot -or $proof.sideCount -ne 1) { throw 'Side chat did not copy its parent context' }
    $resumedSide = $proof.activeSide
    Invoke 'Close side chat' -ByName
    OpenSideChatFromMenu
    Find 'SideComposer' | Out-Null
    $proof = Invoke-RestMethod ($Fixture + '/side-proof')
    if ($proof.activeSide -ne $resumedSide -or $proof.sideCount -ne 1) { throw 'Reopening a side chat created a duplicate instead of resuming it' }
    SetValue 'SideComposer' 'NATIVE_SIDE_QUESTION'
    Invoke 'SideSend'
    $deadline = (Get-Date).AddSeconds(10)
    do { Start-Sleep -Milliseconds 200; $sideState = (Find 'SideStatus').Current.Name } while ($sideState -ne 'Done' -and (Get-Date) -lt $deadline)
    $proof = Invoke-RestMethod ($Fixture + '/side-proof')
    if (!$proof.sideNoTools -or !$proof.parentHeld -or $sideState -ne 'Done') { throw 'Independent side conversation did not complete with tools omitted' }
    Capture 'native-side-chat.png'
    Invoke 'Transfer latest reply…' -ByName
    Find 'SideTransferPreview' | Out-Null
    Invoke 'Transfer' -ByName
    $deadline = (Get-Date).AddSeconds(5)
    do { Start-Sleep -Milliseconds 100; $proof = Invoke-RestMethod ($Fixture + '/side-proof') } while ($proof.queued -eq 0 -and $proof.transferred -eq 0 -and (Get-Date) -lt $deadline)
    if ($proof.queued -ne 1 -or $proof.transferred -ne 0 -or !$proof.parentHeld) { Capture 'native-side-transfer-failed.png'; throw 'Side transfer interrupted its parent instead of queuing' }
    Invoke 'Close side chat' -ByName
    SelectNav 'Games'
    OpenGameTile 1
    Invoke 'GameCell0'
    Find 'Cell 1: X' -ByName | Out-Null
    if (FindOptional 'Agent running' -ByName) { throw 'A run banner covered the game' }
    Invoke-RestMethod -Method Post ($Fixture + '/release-parent') | Out-Null
    $deadline = (Get-Date).AddSeconds(10)
    do { Start-Sleep -Milliseconds 200; $proof = Invoke-RestMethod ($Fixture + '/side-proof') } while ($proof.queued -gt 0 -and (Get-Date) -lt $deadline)
    if ($proof.queued -ne 0 -or $proof.transferred -ne 1) { throw 'Side transfer did not append after the safe boundary' }
    if ((Find 'GameStatus').Current.Name -like 'Paused*') {
        if (!(New-Object -ComObject WScript.Shell).AppActivate($script:process.Id)) { throw 'Could not reactivate the game window' }
        Invoke 'Pause / resume' -ByName
    }
    $ticCell = WaitTicTurn
    Invoke ('GameCell' + $ticCell)
    Find ('Cell ' + ($ticCell + 1) + ': X') -ByName | Out-Null
    Capture 'native-game-agent-ready.png'
    SelectNav 'Chats'
    OpenSideChatFromMenu
    Invoke 'Keep as independent chat' -ByName
    $proof = Invoke-RestMethod ($Fixture + '/side-proof')
    if (!$proof.kept -or $proof.sideCount -ne 0) { throw 'Keep did not preserve the independent chat or remove its expiry' }
    OpenSideChatFromMenu
    Find 'SideComposer' | Out-Null
    $proof = Invoke-RestMethod ($Fixture + '/side-proof')
    if ($proof.sideMessageCount -lt 2) { throw 'A new side chat did not inherit the parent conversation' }
    SetValue 'SideComposer' 'NATIVE_SIDE_WAIT'
    Invoke 'SideSend'
    $deadline = (Get-Date).AddSeconds(10)
    do { Start-Sleep -Milliseconds 100; $proof = Invoke-RestMethod ($Fixture + '/side-proof') } while (!$proof.sideStreamActive -and (Get-Date) -lt $deadline)
    if (!$proof.sideStreamActive) { throw 'Side expiry fixture did not start an active stream' }
    Invoke-RestMethod -Method Post ($Fixture + '/expire-side') | Out-Null
    $deadline = (Get-Date).AddSeconds(10)
    do { Start-Sleep -Milliseconds 200; $proof = Invoke-RestMethod ($Fixture + '/side-proof') } while ((!$proof.sideCancelled -or $proof.sideCount -gt 0) -and (Get-Date) -lt $deadline)
    if (!$proof.sideCancelled -or $proof.sideCount -ne 0 -or !$proof.kept -or (Find 'SideComposer').Current.IsEnabled) { throw 'Expiry did not cancel/delete the temporary chat and retain the kept one' }
    Invoke 'Close side chat' -ByName
    SelectNav 'Games'
    if ((Find 'GameStatus').Current.Name -notmatch '^Paused') { throw 'Returning to chat did not pause the active game' }
    Invoke 'GameLibraryBack'
    AssertGameCards @(0..23 | ForEach-Object { 'GameTile' + $_ }) 'catalog'
    $botCard = WaitForBounds 'GameTile1'
    $regularCard = WaitForBounds 'GameTile0'
    $difficulty = WaitForBounds 'GameDifficulty1'
    if ([Math]::Abs($botCard.Height - $regularCard.Height) -gt 2 -or
        $difficulty.Top -lt $botCard.Top -or $difficulty.Bottom -gt $botCard.Bottom + 2) {
        throw 'The bot difficulty control is not inside a same-height game card'
    }
    if (FindOptional 'GameSaveChoice') { throw 'A save dialog appeared before selecting a game' }
    TestGamePreviews
    OpenGameTile 1 'Cancel' -RequireChoice
    AssertGameCards @(0..23 | ForEach-Object { 'GameTile' + $_ }) 'catalog after cancel'
    SetValue 'GameSearch' 'Gauntlet'
    AssertGameCards @('GameTile15') 'search'
    SetValue 'GameSearch' ''
    Toggle 'FavoriteGame13'
    Toggle 'GameFavoritesFilter'
    AssertGameCards @('GameTile13') 'favorites'
    Toggle 'GameFavoritesFilter'
    SelectChoice 'GameCategory' 'Strategy'
    AssertGameCards @('GameTile1','GameTile4','GameTile12','GameTile23') 'strategy category'
    SelectChoice 'GameCategory' 'All categories'
    (Find 'GameTile0').SetFocus()
    Capture 'native-game-library.png'
    OpenGameTile 0
    Find 'Restart' -ByName | Out-Null
    foreach ($game in @('Tic-Tac-Toe','2048','Minesweeper','Connect Four','Breakout','Memory Match','Pong','Snake','Lights Out','Simon','Odd Color','Orbit','Reversi','Sudoku','Stack','Color Gauntlet','Maze Chase','Flap','Darts','Jigsaw','Block Fit','Falling Blocks','Sand Blocks','Solitaire')) {
        SelectGame $game
        Invoke 'Restart' -ByName
        if ($game -eq 'Tic-Tac-Toe') {
            Invoke 'GameCell0'
            if ((Find 'GameCell0').Current.Name -ne 'Cell 1: X') { throw 'Native tic-tac-toe did not apply the move' }
        }
        if ($game -eq 'Minesweeper') {
            RightClick 'GameCell63'
            $deadline = (Get-Date).AddSeconds(2)
            while ((Find 'GameCell63').Current.Name -notmatch 'flagged$' -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 100 }
            if ((Find 'GameCell63').Current.Name -notmatch 'flagged$') {
                $bounds = WaitForBounds 'GameCell63'
                $targetPoint = New-Object Windows.Point(($bounds.Left + $bounds.Width / 2), ($bounds.Top + $bounds.Height / 2))
                $hit = [Windows.Automation.AutomationElement]::FromPoint($targetPoint).Current
                $status = (Find 'GameStatus').Current.Name
                throw "Minesweeper right click did not mark the tile. At $targetPoint hit $($hit.AutomationId)/$($hit.ClassName). Game status: $status"
            }
            Invoke 'GameCell0'
            if ((Find 'GameStatus').Current.Name -match '^Score 0$') { throw 'Native minesweeper did not reveal the first cell' }
            if ((Find 'GameCell0').Current.Name -notmatch ': [0-8]$') { throw 'Minesweeper did not expose its dug count' }
            Capture 'native-minesweeper.png'
        }
        if ($game -eq 'Connect Four') {
            Invoke 'GameCell35'
            if ((Find 'GameCell35').Current.Name -eq 'Cell 36: empty') { throw 'Native connect four did not drop a piece' }
        }
        if ($game -eq 'Memory Match') {
            Invoke 'GameCell0'
            if ((Find 'GameCell0').Current.Name -eq 'Cell 1: ?') { throw 'Native memory game did not reveal a card' }
        }
        if ($game -eq '2048') {
            foreach ($direction in @('Move left', 'Move right', 'Move up', 'Move down')) {
                Invoke $direction -ByName
                if ((Invoke-RestMethod ($Fixture + '/game-proof')).saves.game -contains '2048') { break }
            }
        }
        if ($game -eq 'Breakout') { Invoke 'Move left' -ByName; Capture 'native-breakout.png' }
        if ($game -eq 'Pong') { Invoke 'Move up' -ByName }
        if ($game -eq 'Snake') { Invoke 'Move right' -ByName }
        if ($game -eq 'Lights Out') {
            $initial = @(0..24 | ForEach-Object { [int]((Find ('GameCell' + $_)).Current.Name -match ': on$') })
            $solution = $null
            # Chase each possible first row; the following row is then forced.
            for ($mask = 0; $mask -lt 32; $mask++) {
                $cells = [int[]]$initial.Clone(); $presses = New-Object 'System.Collections.Generic.List[int]'
                for ($row = 0; $row -lt 5; $row++) { for ($column = 0; $column -lt 5; $column++) {
                    $index = $row * 5 + $column
                    $press = if ($row -eq 0) { ($mask -band (1 -shl $column)) -ne 0 } else { $cells[$index - 5] -eq 1 }
                    if ($press) {
                        $presses.Add($index)
                        foreach ($offset in @(0,-5,5,-1,1)) { $other = $index + $offset; if ($other -ge 0 -and $other -lt 25 -and (($offset -ne -1 -and $offset -ne 1) -or [math]::Floor($other / 5) -eq $row)) { $cells[$other] = $cells[$other] -bxor 1 } }
                    }
                } }
                if (($cells | Measure-Object -Sum).Sum -eq 0) { $solution = $presses; break }
            }
            if ($null -eq $solution) { throw 'Lights Out generated an unsolvable board' }
            foreach ($index in $solution) {
                $id = 'GameCell' + $index
                $before = (Find $id).Current.Name
                Invoke $id
                $deadline = (Get-Date).AddSeconds(3)
                do {
                    Start-Sleep -Milliseconds 50
                    $after = (Find $id).Current.Name
                } while ($after -eq $before -and (Get-Date) -lt $deadline)
                if ($after -eq $before) { throw "Lights Out did not apply the press on $id" }
            }
            if ((Find 'GameStatus').Current.Name -notmatch '^All lights out') { throw 'Lights Out did not recognize its solved board' }
            Capture 'native-lights-out.png'
        }
        if ($game -eq 'Simon') {
            # Catch the next playback from its start, including a deliberate ignored early click.
            Invoke 'Restart' -ByName
            $deadline = (Get-Date).AddSeconds(5); $lit = -1
            do { for ($i=0; $i -lt 4; $i++) { if ((Find ('GameCell' + $i)).Current.Name -match ': lit$') { $lit = $i; break } }; if ($lit -lt 0) { Start-Sleep -Milliseconds 30 } } while ($lit -lt 0 -and (Get-Date) -lt $deadline)
            if ($lit -lt 0) { throw 'Simon did not show its first cue' }
            Invoke ('GameCell' + (($lit + 1) % 4))
            do { Start-Sleep -Milliseconds 50; $state = (Find 'GameStatus').Current.Name } while ($state -notmatch '^Your turn' -and (Get-Date) -lt $deadline)
            if ($state -notmatch '^Your turn') { Capture 'failed-simon.png'; throw ('Simon never enabled pattern input: ' + $state + ' · ' + (Find 'GameStatus').Current.HelpText) }
            Invoke ('GameCell' + $lit)
            if ((Find 'GameStatus').Current.Name -notmatch 'Score 10') { throw 'Simon did not accept the remembered pattern' }
        }
        if ($game -eq 'Odd Color') {
            $tiles = @(0..15 | ForEach-Object { [pscustomobject]@{ Index = $_; Shade = ((Find ('GameCell' + $_)).Current.Name -split ': ')[1] } })
            $odd = $tiles | Group-Object Shade | Where-Object Count -eq 1
            if (!$odd) { throw 'Odd Color did not generate exactly one different tile' }
            Invoke ('GameCell' + $odd.Group[0].Index)
            if ((Find 'GameStatus').Current.Name -notmatch '^Shade 2 · Score 100') { throw 'Odd Color did not advance or score the correct choice' }
            Capture 'native-odd-color.png'
            Invoke 'GameLibraryBack'
            Invoke-RestMethod -Method Post ($Fixture + '/odd-color-round-20') | Out-Null
            OpenGameTile 10 -RequireChoice
            Invoke 'Pause / resume' -ByName
            $color = ((Invoke-RestMethod ($Fixture + '/game-proof')).saves | Where-Object game -eq 'Odd Color').state
            if ($color.OddRound -ne 20) { throw 'Reopening Odd Color replaced its saved fixture progress' }
            Invoke ('GameCell' + $color.OddCell)
            if ((Find 'GameStatus').Current.Name -notmatch '^Shade 21 · Score 2000') { throw 'Odd Color stopped at its previous twenty-round cap' }
            $tiles = @(0..15 | ForEach-Object { [pscustomobject]@{ Index = $_; Shade = ((Find ('GameCell' + $_)).Current.Name -split ': ')[1] } })
            $common = $tiles | Group-Object Shade | Where-Object Count -gt 1
            Invoke ('GameCell' + $common.Group[0].Index)
            $deadline = (Get-Date).AddSeconds(3)
            do {
                $status = (Find 'GameStatus').Current.Name
                if ($status -match '^Different shade missed') { break }
                Start-Sleep -Milliseconds 80
            } while ((Get-Date) -lt $deadline)
            if ($status -notmatch '^Different shade missed') { throw 'Odd Color did not end after a wrong choice' }
        }
        if ($game -eq 'Orbit') {
            Capture 'native-orbit.png'
            Invoke 'Tap orbit' -ByName
            if ((Find 'GameStatus').Current.Name -eq 'Score 0') { throw 'Orbit did not register its timing input' }
        }
        if ($game -eq 'Reversi') {
            if ((Find 'GameCell19').Current.Name -notmatch 'playable$') { throw 'Reversi did not show a legal opening move' }
            if ((Find 'GameCell0').Current.ControlType -eq [Windows.Automation.ControlType]::Button) { throw 'Reversi offered an illegal move' }
            Invoke 'GameCell19'
            if ((Find 'GameCell19').Current.Name -notmatch 'coral$') { throw 'Reversi did not apply the opening move' }
            Capture 'native-reversi.png'
        }
        if ($game -eq 'Sudoku') {
            $sudoku = @(0..80 | ForEach-Object {
                $name = (Find ('GameCell' + $_)).Current.Name
                if ($name -match ': ([1-9]) fixed$') { [int]$Matches[1] } else { 0 }
            })
            $square = 0..80 | Where-Object { $sudoku[$_] -eq 0 -and @($sudoku[([int][Math]::Floor($_ / 9) * 9)..([int][Math]::Floor($_ / 9) * 9 + 8)] | Where-Object { $_ -gt 0 }).Count -gt 0 } | Select-Object -First 1
            $row = [int][Math]::Floor($square / 9)
            $conflict = $sudoku[($row * 9)..($row * 9 + 8)] | Where-Object { $_ -gt 0 } | Select-Object -First 1
            Invoke ('GameCell' + $square)
            Invoke ('SudokuDigit' + $conflict)
            if ((Find 'GameStatus').Current.Name -notmatch 'conflicts') { throw 'Sudoku accepted a conflicting row digit' }
            $column = $square % 9
            $used = @(0..80 | Where-Object { $_ % 9 -eq $column -or [Math]::Floor($_ / 9) -eq $row -or ([Math]::Floor(($_ % 9) / 3) -eq [Math]::Floor($column / 3) -and [Math]::Floor($_ / 27) -eq [Math]::Floor($square / 27)) } | ForEach-Object { $sudoku[$_] })
            $valid = 1..9 | Where-Object { $_ -notin $used } | Select-Object -First 1
            Invoke ('SudokuDigit' + $valid)
            if ((Find ('GameCell' + $square)).Current.Name -ne ('Square ' + ($square + 1) + ': ' + $valid)) { throw 'Sudoku rejected a legal digit' }
            Capture 'native-sudoku.png'
        }
        if ($game -eq 'Stack') {
            Invoke 'Place block' -ByName
            if ((Find 'GameStatus').Current.Name -notmatch '^Level 1') { throw 'Stack did not place its first overlapping block' }
            Capture 'native-stack.png'
        }
        if ($game -eq 'Color Gauntlet') {
            if ((Find 'Use color' -ByName).Current.IsEnabled) { throw 'Gauntlet accepted input during memorization' }
            Capture 'native-gauntlet.png'
            WaitColorInput 1
            Invoke 'Use color' -ByName
            if ((Find 'GameStatus').Current.Name -notmatch '^Remember color 2/5' -or (Find 'Use color' -ByName).Current.IsEnabled) { throw 'Gauntlet did not hide inputs for the next color' }
            WaitColorInput 2
            Invoke 'Use color' -ByName
            WaitColorInput 3
        }
        if ($game -eq 'Maze Chase') {
            Invoke 'Move left' -ByName
            Start-Sleep -Milliseconds 400
            Invoke 'Pause / resume' -ByName
            $maze = ((Invoke-RestMethod ($Fixture + '/game-proof')).saves | Where-Object game -eq 'Maze Chase').state
            if ($maze.Arcade.MazePlayer -eq 202 -or $maze.Score -le 0) { throw 'Maze Chase did not move and collect a dot' }
            Capture 'native-maze-chase.png'
        }
        if ($game -eq 'Flap') {
            Invoke 'ArcadeAction'
            Start-Sleep -Milliseconds 300
            Invoke 'Pause / resume' -ByName
            $flight = ((Invoke-RestMethod ($Fixture + '/game-proof')).saves | Where-Object game -eq 'Flap').state
            if (!$flight.Arcade.FlapStarted -or $flight.Arcade.BirdY -ge 235) { throw 'Flap did not lift the bird' }
            Capture 'native-flap.png'
        }
        if ($game -eq 'Darts') {
            if ((Find 'GameStatus').Current.Name -notmatch '^Dart 1/9 .* Choose horizontal position') { throw 'Darts did not begin with horizontal aim' }
            Invoke 'ArcadeAction'
            if ((Find 'GameStatus').Current.Name -notmatch 'Choose height') { throw 'Darts did not lock horizontal aim' }
            Invoke 'ArcadeAction'
            if ((Find 'GameStatus').Current.Name -notmatch '^Dart 2/9 .* Choose horizontal position') { throw 'Darts did not return to horizontal aim after throwing' }
            Invoke 'ArcadeAction'
            if ((Find 'GameStatus').Current.Name -notmatch '^Dart 2/9 .* Choose height') { throw 'Darts did not register the first throw' }
            Capture 'native-darts.png'
        }
        if ($game -eq 'Jigsaw') {
            $emptyTiles = @(0..15 | Where-Object { (Find ('GameCell' + $_)).Current.Name -eq 'Empty square' })
            if ($emptyTiles.Count -ne 1) { throw 'Jigsaw did not expose a single empty square' }
            $blank = $emptyTiles[0]
            $adjacent = @(0..15 | Where-Object { [Math]::Abs($_ % 4 - $blank % 4) + [Math]::Abs([Math]::Floor($_ / 4) - [Math]::Floor($blank / 4)) -eq 1 })
            $distant = 0..15 | Where-Object { $_ -ne $blank -and $_ -notin $adjacent } | Select-Object -First 1
            DragGameCell $distant $blank
            if ((Find ('GameCell' + $blank)).Current.Name -ne 'Empty square') { throw 'Jigsaw accepted a nonadjacent drag' }
            DragGameCell $adjacent[0] $blank
            $deadline = (Get-Date).AddSeconds(3)
            do {
                $puzzle = ((Invoke-RestMethod ($Fixture + '/game-proof')).saves | Where-Object game -eq 'Jigsaw').state
                if ($puzzle.Moves -eq 1) { break }
                Start-Sleep -Milliseconds 100
            } while ((Get-Date) -lt $deadline)
            if ($puzzle.Moves -ne 1 -or (Find ('GameCell' + $adjacent[0])).Current.Name -ne 'Empty square') { throw 'Jigsaw did not slide the adjacent piece' }
            Capture 'native-jigsaw.png'
        }
        if ($game -eq 'Block Fit') {
            Invoke 'GameCell0'
            $fit = ((Invoke-RestMethod ($Fixture + '/game-proof')).saves | Where-Object game -eq 'Block Fit').state
            if ($fit.Moves -ne 1 -or @($fit.Board | Where-Object { $_ -gt 0 }).Count -eq 0 -or $fit.Blocks.Tray[0] -ne -1) { throw 'Block Fit did not consume and place its first shape' }
            Capture 'native-block-fit.png'
        }
        if ($game -in @('Falling Blocks','Sand Blocks')) {
            Invoke 'Rotate' -ByName
            Invoke 'HardDrop'
            Invoke 'Pause / resume' -ByName
            $state = ((Invoke-RestMethod ($Fixture + '/game-proof')).saves | Where-Object game -eq $game).state
            $expected = if ($game -eq 'Sand Blocks') { 64 } else { 4 }
            if ($state.Moves -ne 1 -or @($state.Blocks.Grid | Where-Object { $_ -gt 0 }).Count -ne $expected) { throw ('Hard drop did not lock the expected cells: ' + $game) }
            Capture ('native-' + $game.Replace(' ', '-').ToLowerInvariant() + '.png')
        }
        if ($game -eq 'Solitaire') {
            Invoke 'SolStock'
            if ((Find 'SolWaste').Current.Name -notmatch '^Waste:') { throw 'Solitaire did not draw from stock' }
            $wasteName = (Find 'SolWaste').Current.Name
            Capture 'native-solitaire.png'
        }
    }
    Invoke 'GameLibraryBack'
    Toggle 'GameRecentFilter'
    if (@(GameCards).Count -ne 8 -or 'GameTile23' -notin @(GameCards)) { throw 'Recent games did not contain the eight latest saves' }
    Toggle 'GameRecentFilter'
    TestWorkspaceInputs
    if (!(Test-Path -LiteralPath (Join-Path $ReportDirectory 'native-session.bin'))) { throw 'Encrypted session missing' }
    SelectNav 'Settings'
    SelectSettingsCategory 'Appearance'
    SelectChoice 'TextFontFamily' 'Space Grotesk'
    SelectChoice 'CodeFontFamily' 'Consolas'
    SelectNav 'Chats'
    SetValue 'Composer' 'Typography sample'
    $font = (Find 'Composer').GetCurrentPattern([Windows.Automation.TextPattern]::Pattern).DocumentRange.GetAttributeValue([Windows.Automation.TextPattern]::FontNameAttribute)
    if ($font -notmatch 'Space Grotesk') { throw ('Cached chat did not update its text font: ' + $font) }
    SetValue 'Composer' ''
    SelectNav 'Terminal'
    $font = (Find 'TerminalOutput').GetCurrentPattern([Windows.Automation.TextPattern]::Pattern).DocumentRange.GetAttributeValue([Windows.Automation.TextPattern]::FontNameAttribute)
    if ($font -notmatch 'Consolas') { throw ('Cached terminal did not update its independent code font: ' + $font) }
    Capture 'native-typography-roles.png'
    SelectNav 'Settings'
    SelectSettingsCategory 'Appearance'
    SelectChoice 'TextFontFamily' 'Rubik'
    SelectChoice 'CodeFontFamily' 'JetBrains Mono'
    SelectNav 'Chats'
    OpenSideChatFromMenu
    Find 'SideComposer' | Out-Null
    Invoke 'Close side chat' -ByName
    CloseApp
    Invoke-RestMethod -Method Post ($Fixture + '/expire-side') | Out-Null
    Invoke-RestMethod -Method Post ($Fixture + '/poison-font-sizes') | Out-Null
    Launch
    Find 'Sign out' -ByName | Out-Null
    $proof = Invoke-RestMethod ($Fixture + '/side-proof')
    if ($proof.sideCount -ne 0 -or !$proof.kept) { throw 'Startup did not purge expired side chats while preserving kept history' }
    SelectNav 'Settings'
    SelectSettingsCategory 'Appearance'
    SelectChoice 'CodeFontFamily' 'Consolas'
    $fontProof = Invoke-RestMethod ($Fixture + '/font-proof')
    if ($fontProof.text -ne '14' -or $fontProof.code -ne '14') { throw 'Non-finite font sizes prevented recovery to valid defaults' }
    $savedGames = (Invoke-RestMethod ($Fixture + '/game-proof')).saves
    if ($savedGames.Count -ne 24) { throw 'Not all twenty-four games were persisted' }
    SelectNav 'Games'
    Toggle 'GameFavoritesFilter'
    AssertGameCards @('GameTile13') 'restored favorites'
    Toggle 'GameFavoritesFilter'
    OpenGameTile 1 -RequireChoice
    if ((Find 'GameStatus').Current.Name -notmatch '^Paused') { throw 'Restored game started without resume consent' }
    if ((Find 'GameCell0').Current.Name -ne 'Cell 1: X') { throw 'Tic-tac-toe move was lost across process restart' }
    $pausedCell = 1..8 | Where-Object { (Find ('GameCell' + $_)).Current.Name -match 'empty$' } | Select-Object -First 1
    $pausedSquare = Find ('GameCell' + $pausedCell)
    if ($pausedSquare.Current.IsEnabled -and $pausedSquare.Current.ControlType -eq [Windows.Automation.ControlType]::Button) { Invoke ('GameCell' + $pausedCell) }
    if ((Find ('GameCell' + $pausedCell)).Current.Name -notmatch 'empty$') { throw 'Paused game accepted a move' }
    Invoke 'Pause / resume' -ByName
    $empty = WaitTicTurn
    Invoke ('GameCell' + $empty)
    if ((Find ('GameCell' + $empty)).Current.Name -ne ('Cell ' + ($empty + 1) + ': X')) { throw 'Resumed game did not accept input' }
    foreach ($game in @('2048','Minesweeper','Memory Match','Lights Out','Simon','Odd Color','Orbit')) {
        SelectGame $game
        $saved = ($savedGames | Where-Object game -eq $game).state
        if ($game -in @('2048','Memory Match')) {
            foreach ($i in 0..15) {
                $expected = if ($game -eq '2048') { if ($saved.Board[$i] -gt 0) { [string]$saved.Board[$i] } else { 'empty' } } else { if ($saved.Revealed[$i]) { [string]$saved.Board[$i] } else { '?' } }
                if ((Find ('GameCell' + $i)).Current.Name -ne ('Cell ' + ($i + 1) + ': ' + $expected)) { throw ('Restored board mismatch: ' + $game + ' cell ' + $i) }
            }
        }
        if ($game -eq 'Lights Out' -and (Find 'GameStatus').Current.Name -notmatch '^All lights out') { throw 'Completed game result was lost on restart' }
        if ($game -eq 'Odd Color' -and (Find 'GameStatus').Current.Name -notmatch '^Different shade missed') { throw 'Ended color game was not retained' }
        if ($game -eq 'Simon') {
            if ((Find 'GameStatus').Current.Name -notmatch '^Paused') { throw 'Simon replay advanced without resume' }
            Invoke 'Pause / resume' -ByName
            $deadline = (Get-Date).AddSeconds(5)
            do { Start-Sleep -Milliseconds 100; $state = (Find 'GameStatus').Current.Name } while ($state -notmatch '^Your turn' -and (Get-Date) -lt $deadline)
            if ($state -notmatch '^Your turn') { throw 'Restored Simon timer did not resume' }
            $start = $saved.SimonInput
            for ($i = $start; $i -lt $saved.Sequence.Count; $i++) { Invoke ('GameCell' + $saved.Sequence[$i]) }
            if ((Find 'GameStatus').Current.Name -notmatch 'Score 30') { throw 'Restored Simon sequence did not retain its next round' }
        }
    }
    SelectGame 'Reversi'
    if ((Find 'GameCell19').Current.Name -notmatch 'coral$') { throw 'Reversi move was lost across restart' }
    SelectGame 'Sudoku'
    $savedSudoku = ($savedGames | Where-Object game -eq 'Sudoku').state
    $selected = $savedSudoku.SelectedSquare
    if ((Find ('GameCell' + $selected)).Current.Name -ne ('Square ' + ($selected + 1) + ': ' + $savedSudoku.Sudoku[$selected])) { throw 'Sudoku entered digit was lost across restart' }
    SelectGame 'Stack'
    $savedStack = ($savedGames | Where-Object game -eq 'Stack').state
    if ((Find 'GameStatus').Current.Name -ne ('Paused · Score ' + $savedStack.Score)) { throw 'Stack score was lost across restart' }
    SelectGame 'Color Gauntlet'
    if ((Find 'GameStatus').Current.Name -notmatch '^Paused') { throw 'Gauntlet did not restore paused' }
    Invoke 'Pause / resume' -ByName
    if ((Find 'GameStatus').Current.Name -notmatch '^Recreate color 3/5') { throw 'Gauntlet did not restore the next color' }
    3..5 | ForEach-Object { WaitColorInput $_; Invoke 'Use color' -ByName }
    if ((Find 'GameStatus').Current.Name -notmatch '^Gauntlet complete') { throw 'Gauntlet did not finish all five colors' }
    SelectGame 'Maze Chase'
    $savedMaze = ($savedGames | Where-Object game -eq 'Maze Chase').state
    if ((Find 'GameStatus').Current.Name -ne ('Paused · Score ' + $savedMaze.Score)) { throw 'Maze Chase score was lost on restart' }
    SelectGame 'Flap'
    if ((Find 'GameStatus').Current.Name -notmatch '^Paused') { throw 'Flap did not restore paused' }
    Invoke 'Pause / resume' -ByName
    $deadline = (Get-Date).AddSeconds(8)
    do { Start-Sleep -Milliseconds 100; $state = (Find 'GameStatus').Current.Name } while ($state -notmatch '^(Flight ended|Wing clipped)' -and (Get-Date) -lt $deadline)
    if ($state -notmatch '^(Flight ended|Wing clipped)') { throw 'Resumed Flap physics never reached a collision' }
    SelectGame 'Darts'
    Invoke 'Pause / resume' -ByName
    if ((Find 'GameStatus').Current.Name -notmatch '^Dart 2/9 .* Choose height') { throw 'Darts lost the locked axis on restart' }
    1..15 | ForEach-Object { Invoke 'ArcadeAction' }
    if ((Find 'GameStatus').Current.Name -notmatch '^Nine darts thrown') { throw 'Darts did not complete nine throws' }
    SelectGame 'Jigsaw'
    $pieces = [int[]](($savedGames | Where-Object game -eq 'Jigsaw').state.Board[0..15])
    for ($i = 0; $i -lt 16; $i++) {
        $expected = if ($pieces[$i] -eq 15) { 'Empty square' } else { 'Tile ' + ($i + 1) + ' · Piece ' + ($pieces[$i] + 1) }
        if ((Find ('GameCell' + $i)).Current.Name -ne $expected) { throw 'Jigsaw board was lost across restart' }
    }
    Invoke 'GameLibraryBack'
    Invoke-RestMethod -Method Post ($Fixture + '/jigsaw-endgame') | Out-Null
    OpenGameTile 19 -RequireChoice
    Invoke 'Pause / resume' -ByName
    DragGameCell 15 14
    $deadline = (Get-Date).AddSeconds(3)
    while ((Find 'GameStatus').Current.Name -notmatch '^Picture complete' -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 100 }
    if ((Find 'GameStatus').Current.Name -notmatch '^Picture complete') { throw 'Jigsaw did not recognize the solved picture' }
    SelectGame 'Block Fit'
    $savedFit = ($savedGames | Where-Object game -eq 'Block Fit').state
    $filled = 0..63 | Where-Object { $savedFit.Board[$_] -gt 0 } | Select-Object -First 1
    if ((Find ('GameCell' + $filled)).Current.Name -notmatch 'filled$') { throw 'Block Fit lost the placed piece' }
    foreach ($game in @('Falling Blocks','Sand Blocks')) {
        SelectGame $game
        $savedBlock = ($savedGames | Where-Object game -eq $game).state
        if ((Find 'GameStatus').Current.Name -ne ('Paused · Score ' + $savedBlock.Score)) { throw ('Restored block score mismatch: ' + $game) }
        Invoke 'Pause / resume' -ByName
        Start-Sleep -Milliseconds 1200
        Invoke 'HardDrop'
        Invoke 'Pause / resume' -ByName
        $continued = ((Invoke-RestMethod ($Fixture + '/game-proof')).saves | Where-Object game -eq $game).state
        if ($continued.Moves -lt 2) { throw ('Restored falling game did not continue: ' + $game) }
    }
    SelectGame 'Solitaire'
    if ((Find 'SolWaste').Current.Name -ne $wasteName) { throw 'Solitaire waste was lost across restart' }
    SelectGame 'Snake'
    if ((Invoke-RestMethod ($Fixture + '/game-proof')).saves.game -notcontains 'Snake') { throw 'Snake had no save before Restart' }
    Invoke 'Restart' -ByName
    $windowPattern = $script:window.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern)
    $windowPattern.SetWindowVisualState([Windows.Automation.WindowVisualState]::Minimized)
    Start-Sleep -Milliseconds 400
    $windowPattern.SetWindowVisualState([Windows.Automation.WindowVisualState]::Normal)
    if ((Find 'GameStatus').Current.Name -notmatch '^Paused') { throw 'Losing window activation did not pause the game' }
    SelectNav 'Chats'
    $beforeSnake = ((Invoke-RestMethod ($Fixture + '/game-proof')).saves | Where-Object game -eq 'Snake').state
    Start-Sleep -Seconds 2
    $afterSnake = ((Invoke-RestMethod ($Fixture + '/game-proof')).saves | Where-Object game -eq 'Snake').state
    if ($beforeSnake -or $afterSnake) { throw 'Restarting then leaving an untouched game left a save' }
    Invoke-RestMethod -Method Post ($Fixture + '/corrupt-game') | Out-Null
    Invoke-RestMethod -Method Post ($Fixture + '/solitaire-endgame') | Out-Null
    CloseApp
    Launch
    Find 'Sign out' -ByName | Out-Null
    SelectNav 'Games'
    OpenGameTile 0
    Invoke 'Move right' -ByName
    $repaired = ((Invoke-RestMethod ($Fixture + '/game-proof')).saves | Where-Object game -eq 'Snake').state
    if ($repaired.Version -ne 1 -or $repaired.Snake.Count -ne 3) { throw 'Invalid game save did not recover safely' }
    Capture 'native-restored-game.png'
    SelectGame 'Solitaire'
    Invoke 'Pause / resume' -ByName
    Invoke 'SolWaste'
    Invoke 'SolFoundation0'
    if ((Find 'GameStatus').Current.Name -ne 'Solitaire complete · Score 520') { throw 'Solitaire did not complete the last suited foundation' }
    Invoke 'GameLibraryBack'
    Find 'PERSONAL BEST  520' -ByName | Out-Null
    OpenGameTile 23 'New game' -RequireChoice
    if ((Find 'GameStatus').Current.Name -notmatch '^Foundations 0/52') { throw 'New game choice did not replace the save' }
    PressEnterOn 'SignOutButton'
    Find 'Sign out of Krono Agent?' -ByName | Out-Null
    Invoke 'Cancel' -ByName
    $dialogTitle = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, 'Sign out of Krono Agent?')
    $deadline = (Get-Date).AddSeconds(5)
    do {
        Start-Sleep -Milliseconds 100
        $open = $script:window.FindFirst([Windows.Automation.TreeScope]::Descendants, $dialogTitle)
        $ready = !$open -and (Find 'SignOutButton').Current.IsEnabled
    } while (!$ready -and (Get-Date) -lt $deadline)
    if (!$ready) { throw 'Canceling sign-out did not return control to the current page' }
    Find 'GameStatus' | Out-Null
    if (!(Test-Path -LiteralPath (Join-Path $ReportDirectory 'native-session.bin'))) { throw 'Canceling sign-out removed the local session' }
    if (!(Find 'Games' -ByName).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Current.IsSelected) { throw 'Canceling sign-out lost the selected page' }
    (Find 'SignOutButton').SetFocus()
    Start-Sleep -Milliseconds 500
    PressEnterOn 'SignOutButton'
    Invoke 'Sign out now' -ByName
    Find 'LoginButton' | Out-Null
    if (Test-Path -LiteralPath (Join-Path $ReportDirectory 'native-session.bin')) { throw 'Logout retained local session' }
    SetValue 'EmailInput' 'native-fixture@example.com'
    SetValue 'PasswordInput' 'fixture-password'
    Start-Sleep -Milliseconds 150
    Invoke 'LoginButton'
    Find 'Sign out' -ByName | Out-Null
    Find 'Composer' | Out-Null
    $before = (Invoke-RestMethod ($Fixture + '/assertions')).completions
    if (!(Find 'Chats' -ByName).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Current.IsSelected) { throw 'Re-login left the navigation on Sign out' }
    SelectChoice 'Mode' 'chat'
    SetValue 'Composer' 'Native after manual login'
    Invoke 'Send' -ByName
    $deadline = (Get-Date).AddSeconds(10)
    do { Start-Sleep -Milliseconds 100; $after = (Invoke-RestMethod ($Fixture + '/assertions')).completions } while ($after -le $before -and (Get-Date) -lt $deadline)
    if ($after -le $before) { throw 'Chat no longer worked after manual logout and login' }
    Find 'Send' -ByName | Out-Null
    SelectNav 'Settings'
    SelectSettingsCategory 'Account'
    Toggle 'AccountSyncEnabled'
    $deadline = (Get-Date).AddSeconds(20)
    do { Start-Sleep -Milliseconds 150; $sync = (Find 'AccountSyncStatus').Current.Name } while ($sync -notmatch '^Account data is up to date' -and (Get-Date) -lt $deadline)
    if ($sync -notmatch '^Account data is up to date') { throw ('Native account sync did not complete: ' + $sync) }
    $syncProof = Invoke-RestMethod ($Fixture + '/sync-proof')
    if ($syncProof.memory -ne 'Native global memory fixture' -or $syncProof.games -ne 24 -or $syncProof.sideLeaked) { throw 'Native account sync did not upload the expected data scope' }
    Invoke-RestMethod -Method Post ($Fixture + '/sync-remote-memory') | Out-Null
    Invoke-RestMethod -Method Post ($Fixture + '/edit-local-memory') | Out-Null
    SelectNav 'Settings'
    SelectSettingsCategory 'Account'
    Invoke 'Sync now' -ByName
    Find 'Review differences' -ByName | Out-Null
    Invoke 'Review differences' -ByName
    Find 'Resolve account differences' -ByName | Out-Null
    Invoke 'Use cloud' -ByName
    $deadline = (Get-Date).AddSeconds(10)
    do { Start-Sleep -Milliseconds 150; $sync = (Find 'AccountSyncStatus').Current.Name } while ($sync -notmatch '^Account data is up to date' -and (Get-Date) -lt $deadline)
    if ($sync -notmatch '^Account data is up to date') { throw ('Native conflict choice did not resolve: ' + $sync) }
    if ((Invoke-RestMethod ($Fixture + '/local-memory')).content -ne 'Cloud fixture memory') { throw 'Native conflict choice did not restore the cloud memory' }
    Capture 'native-synced-memory.png'
    SelectNav 'Chats'
    SetValue 'Composer' 'Unsent draft during a scheduled run'
    SelectNav 'Scheduled tasks'
    Invoke '+ New task' -ByName
    SetValue 'ScheduleName' 'Native scheduled fixture'
    SetValue 'SchedulePrompt' 'NATIVE_SCHEDULE_PROOF'
    SelectChoice 'ScheduleProvider' 'OpenAI'
    SelectChoice 'ScheduleModel' 'gpt-native-fixture-model'
    SetValue 'ScheduleFirstRun' ((Get-Date).AddDays(-1).ToString('yyyy-MM-dd, HH:mm', [Globalization.CultureInfo]::InvariantCulture))
    PressEnterOn 'ScheduleFirstRun'
    if (@((Invoke-RestMethod ($Fixture + '/schedule-proof')).runs).Count -ne 0) { throw 'Scheduled task ran before opting in' }
    Toggle 'ScheduleEnabled'
    $deadline = (Get-Date).AddSeconds(15)
    do {
        $scheduled = Invoke-RestMethod ($Fixture + '/schedule-proof')
        if ($scheduled.response -eq 'Native scheduled result.') { break }
        Start-Sleep -Milliseconds 150
    } while ((Get-Date) -lt $deadline)
    if ($scheduled.runs.Count -ne 1 -or $scheduled.runs[0].state -ne 'completed' -or $scheduled.response -ne 'Native scheduled result.') { throw 'Due scheduled task did not complete exactly once' }
    Find 'Open run conversation' -ByName | Out-Null
    Capture 'native-scheduled-task.png'
    Invoke 'Open run conversation' -ByName
    if ((Find 'Composer').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -ne 'Unsent draft during a scheduled run') { throw 'Scheduled task overwrote the unsent draft' }
    $attachment = Join-Path $ReportDirectory 'fixture-attachment.txt'
    [IO.File]::WriteAllText($attachment, ('ATTACHMENT_PROOF_TEXT ' + (-join [char[]](0x05E9, 0x05DC, 0x05D5, 0x05DD))), [Text.UTF8Encoding]::new($false))
    AttachFixture $attachment
    Capture 'native-attachment.png'
    SelectChoice 'Mode' 'chat'
    SetValue 'Composer' 'Use the selected fixture file'
    Invoke 'Send' -ByName
    $deadline = (Get-Date).AddSeconds(10)
    do { Start-Sleep -Milliseconds 150; $attachmentProof = Invoke-RestMethod ($Fixture + '/attachment-proof') } while (!$attachmentProof.accepted -and (Get-Date) -lt $deadline)
    if (!$attachmentProof.accepted) { throw 'Attachment content did not reach Chat mode without its local path or tools' }
    Invoke-RestMethod -Method Post ($Fixture + '/revoke') | Out-Null
    CloseApp
    Launch
    Find 'LoginButton' | Out-Null
    if (Test-Path -LiteralPath (Join-Path $ReportDirectory 'native-session.bin')) { throw 'Revoked session was retained after restart' }
    Write-Output 'NATIVE_SMOKE_PASS: native auth, account sync/conflict UI, scheduled result, scoped memory, cloud/local profiles, complete streams, command approval, side chats, 24 games, PTY, WebView2, restart and revocation'
} catch {
    Write-Output $_.ScriptStackTrace
    throw
} finally { CloseApp }
