param([string]$Action="list",[int]$X=0,[int]$Y=0,[int]$Index=-1)
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type @'
using System;
using System.Runtime.InteropServices;
public class M {
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x,int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f,uint dx,uint dy,uint d,UIntPtr e);
  public static void Click(int x,int y){ SetCursorPos(x,y); mouse_event(0x0002,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(60); mouse_event(0x0004,0,0,0,UIntPtr.Zero); }
}
'@
$root=[System.Windows.Automation.AutomationElement]::RootElement
$cond=New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty,"猫爪影视")
$w=$root.FindFirst([System.Windows.Automation.TreeScope]::Children,$cond)
$bc=New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty,[System.Windows.Automation.ControlType]::Button)
$btns=$w.FindAll([System.Windows.Automation.TreeScope]::Descendants,$bc)
$i=0
foreach($b in $btns){
  $r=$b.Current.BoundingRectangle
  if($r.Width -gt 0){ Write-Output ("{0}`t{1}`t{2}`t{3}`t{4}" -f $i,$b.Current.Name,[int]($r.X+$r.Width/2),[int]($r.Y+$r.Height/2),$b.Current.AutomationId); }
  $i++
}
if($Action -eq "click"){
  $b=$btns[$Index]
  $r=$b.Current.BoundingRectangle
  [M]::Click([int]($r.X+$r.Width/2),[int]($r.Y+$r.Height/2))
  Write-Output "clicked $Index at $([int]($r.X+$r.Width/2)),$([int]($r.Y+$r.Height/2))"
}
