param([string]$Action = "shot", [string]$Name = "", [int]$Index = 0, [string]$Out = "")
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing, System.Windows.Forms

function Get-Win {
    param([string]$titleLike = "猫爪")
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, "猫爪影视")
    $w = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $cond)
    if ($null -eq $w) {
        $all = $root.FindAll([System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition)
        foreach ($e in $all) { if ($e.Current.Name -like "*猫爪*") { return $e } }
    }
    return $w
}

function Shot([string]$path) {
    $w = Get-Win
    $r = $w.Current.BoundingRectangle
    $bmp = New-Object System.Drawing.Bitmap([int]$r.Width, [int]$r.Height)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen([int]$r.X, [int]$r.Y, 0, 0, $bmp.Size)
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
    Write-Output "saved $path $($r.Width)x$($r.Height)"
}

function Find-All([string]$name) {
    $w = Get-Win
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $name)
    return $w.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)
}

function Invoke-El($el) {
    $p = $el.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
    $p.Invoke()
    Start-Sleep -Milliseconds 600
}

switch ($Action) {
    "shot" { Shot $Out }
    "click" {
        $els = Find-All $Name
        Write-Output "matches=$($els.Count)"
        if ($els.Count -gt $Index) { Invoke-El $els[$Index]; Write-Output "clicked $Name[$Index]" }
    }
    "list" {
        $w = Get-Win
        $all = $w.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
        $i = 0
        foreach ($e in $all) {
            $n = $e.Current.Name
            if ($n) { Write-Output "$i`t$($e.Current.ControlType.ProgrammaticName)`t$n" }
            $i++
        }
    }
}
