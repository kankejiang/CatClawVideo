param([string]$Action = "printshot", [string]$Name = "", [int]$Index = 0, [string]$Out = "", [string]$Text = "")
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing

Add-Type @'
using System;
using System.Runtime.InteropServices;
public class WinCap {
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
}
'@

function Get-App {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, "猫爪影视")
    $w = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $cond)
    if ($null -eq $w) {
        $all = $root.FindAll([System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition)
        foreach ($e in $all) { if ($e.Current.Name -like "*猫爪*") { return $e } }
    }
    return $w
}

function PrintShot([string]$path) {
    $p = Get-Process CatClawVideo | Select-Object -First 1
    $h = $p.MainWindowHandle
    $r = New-Object WinCap+RECT
    [WinCap]::GetWindowRect($h, [ref]$r) | Out-Null
    $w = $r.Right - $r.Left; $ht = $r.Bottom - $r.Top
    $bmp = New-Object System.Drawing.Bitmap($w, $ht)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $hdc = $g.GetHdc()
    $ok = [WinCap]::PrintWindow($h, $hdc, 2)
    $g.ReleaseHdc($hdc); $g.Dispose()
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
    Write-Output "printwindow=$ok ${w}x${ht} -> $path"
}

function Find-All([string]$name) {
    $w = Get-App
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $name)
    return $w.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)
}

switch ($Action) {
    "printshot" { PrintShot $Out }
    "click" {
        $els = Find-All $Name
        Write-Output "matches=$($els.Count)"
        if ($els.Count -gt $Index) {
            $el = $els[$Index]
            $done = $false
            foreach ($pt in @([System.Windows.Automation.InvokePattern]::Pattern,
                              [System.Windows.Automation.SelectionItemPattern]::Pattern,
                              [System.Windows.Automation.TogglePattern]::Pattern)) {
                try {
                    $obj = $el.GetCurrentPattern($pt)
                    if ($pt -eq [System.Windows.Automation.SelectionItemPattern]::Pattern) { $obj.Select() }
                    elseif ($pt -eq [System.Windows.Automation.TogglePattern]::Pattern) { $obj.Toggle() }
                    else { $obj.Invoke() }
                    Write-Output "clicked $Name[$Index] via $($pt.ProgrammaticName)"
                    $done = $true
                    break
                } catch { }
            }
            if (-not $done) { Write-Output "no pattern for $Name[$Index]" }
            Start-Sleep -Milliseconds 800
        }
    }
    "tap" {
        $els = Find-All $Name
        Write-Output "matches=$($els.Count)"
        if ($els.Count -le $Index) { break }
        $el = $els[$Index]
        $cur = $el
        for ($lvl = 0; $lvl -lt 6 -and $null -ne $cur; $lvl++) {
            foreach ($pt in @([System.Windows.Automation.InvokePattern]::Pattern,
                              [System.Windows.Automation.SelectionItemPattern]::Pattern,
                              [System.Windows.Automation.TogglePattern]::Pattern,
                              [System.Windows.Automation.ExpandCollapsePattern]::Pattern,
                              [System.Windows.Automation.AutomationPattern]::LookupById(10018))) {
                try {
                    $obj = $cur.GetCurrentPattern($pt)
                    switch ($pt.Id) {
                        10010 { $obj.Select() }
                        10015 { $obj.Toggle() }
                        10005 { $obj.Expand() }
                        10018 { $obj.DoDefaultAction() }
                        default { $obj.Invoke() }
                    }
                    Write-Output "tapped '$Name' level=$lvl type=$($cur.Current.ControlType.ProgrammaticName) via $($pt.ProgrammaticName)"
                    Start-Sleep -Milliseconds 900
                    break
                } catch { }
            }
            $cur = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($cur)
        }
    }
    "list" {
        $w = Get-App
        $all = $w.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
        $i = 0
        foreach ($e in $all) { if ($e.Current.Name) { Write-Output "$i`t$($e.Current.ControlType.ProgrammaticName)`t$($e.Current.Name)" }; $i++ }
    }
    "type" {
        $els = Find-All $Name
        if ($els.Count -gt $Index) {
            $els[$Index].GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($Text)
            Write-Output "typed into $Name[$Index]"
        }
    }
}
