param([string]$QaRoot = [IO.Path]::GetTempPath(), [switch]$VerifySample, [string]$ProgramDirectory)

# Exercise the actual application and its embedded theme. Use a fresh profile and
# process-scoped environment override. Never attach to an existing PairDesk window.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
if (!$ProgramDirectory) { $ProgramDirectory = Join-Path $PSScriptRoot '..' }
$exe = (Resolve-Path -LiteralPath (Join-Path $ProgramDirectory 'PairDesk.exe')).Path
$base = Join-Path ([IO.Path]::GetFullPath($QaRoot)) ('PairDesk-Smoke-' + [Guid]::NewGuid().ToString('N'))
if (Test-Path -LiteralPath $base) { throw 'Smoke directory is not new.' }
$source = [IO.Directory]::CreateDirectory((Join-Path $base 'Order sample')).FullName
$profileDir = [IO.Directory]::CreateDirectory((Join-Path $base 'Empty profile')).FullName
$sample = Join-Path $source 'Receipt.cs'
[IO.File]::WriteAllText($sample, 'class Receipt { public int Amount; }', [Text.UTF8Encoding]::new($false))
$digest = (Get-FileHash -LiteralPath $sample -Algorithm SHA256).Hash
$draft = 'Check the order amount. Keep this draft unsent.'
$version = [Diagnostics.FileVersionInfo]::GetVersionInfo($exe).ProductVersion
$steps = @()
$observed = $null

function Find-PairDeskSmokeControl([Diagnostics.Process]$Client, [string]$ControlId) {
    $pidFilter = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty, [int]$Client.Id)
    $idFilter = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $ControlId)
    $until = [DateTime]::UtcNow.AddSeconds(22)
    do {
        Start-Sleep -Milliseconds 180
        $Client.Refresh()
        if ($Client.HasExited) { throw 'Production client exited before the expected screen.' }
        $windows = [System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, $pidFilter)
        foreach ($window in $windows) {
            $control = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $idFilter)
            if ($null -ne $control -and !$control.Current.IsOffscreen) { return $control }
        }
    } while ([DateTime]::UtcNow -lt $until)
    $available = foreach ($window in $windows) {
        foreach ($child in $window.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
            if ($child.Current.AutomationId) { $child.Current.AutomationId + '(' + $child.Current.IsOffscreen + ')' }
        }
    }
    throw "No visible control $ControlId in the new process. IDs (offscreen) $($available -join ', ')"
}

$previous = $env:PAIRDESK_DATA_DIR
try {
    $env:PAIRDESK_DATA_DIR = $profileDir
    foreach ($stage in @('first','project','reopen')) {
        $options = @{ FilePath=$exe; PassThru=$true; WindowStyle='Hidden' }
        if ($stage -eq 'project') { $options.ArgumentList = @('"' + $source + '"') }
        $client = Start-Process @options
        try {
            $id = if ($stage -eq 'first') { 'OpenProject' } else { 'ProjectGoal' }
            $item = Find-PairDeskSmokeControl $client $id
            if ($stage -eq 'first' -and $VerifySample) {
                foreach ($controlId in @('OfflineExample','OfflineOpinion','OfflineRevise','PreviewOfflineCheck')) {
                    $button = Find-PairDeskSmokeControl $client $controlId
                    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
                }
                $confirm = Find-PairDeskSmokeControl $client 'AllowOfflineCheck'
                $execute = Find-PairDeskSmokeControl $client 'RunOfflineCheck'
                $check = $confirm.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
                if ($execute.Current.IsEnabled -or $check.Current.ToggleState -ne [System.Windows.Automation.ToggleState]::Off) {
                    throw 'The production example was already authorized.'
                }
                $check.Toggle()
                $execute.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
                $header = Find-PairDeskSmokeControl $client 'OfflineMeasured'
                $scope = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($header)
                $text = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)
                $labels = @($scope.FindAll([System.Windows.Automation.TreeScope]::Descendants, $text) | ForEach-Object { $_.Current.Name })
                foreach ($amount in @('1.00','1.01','2.50','0.00')) {
                    if ($labels -notcontains $amount) { throw "No result for $amount in production sample." }
                }
                $observed = [ordered]@{ AuthorizedOnDemand=$true; Values=$labels }
                foreach ($dialogButton in @('RunResultClose','OfflineClose')) {
                    $dismiss = Find-PairDeskSmokeControl $client $dialogButton
                    $dismiss.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
                }
                $item = Find-PairDeskSmokeControl $client $id
            }
            if ($stage -ne 'first') {
                $value = $item.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
                if ($stage -eq 'project') {
                    $value.SetValue($draft)
                    $theme = Find-PairDeskSmokeControl $client 'ToggleTheme'
                    $theme.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
                    Start-Sleep -Milliseconds 350
                }
                if ($value.Current.Value -ne $draft) { throw 'The unsent draft was lost.' }
            }
            $steps += [pscustomobject]@{ Step=$stage; Action=$item.Current.Name; Id=$id; Responsive=$client.Responding }
        } finally {
            $client.Refresh()
            if (!$client.HasExited) {
                [void]$client.CloseMainWindow()
                if (!$client.WaitForExit(8000)) { throw 'The smoke-test window did not close normally.' }
            }
        }
        if ($client.ExitCode -ne 0) { throw "Production client exited with code $($client.ExitCode)." }
    }
} finally {
    $env:PAIRDESK_DATA_DIR = $previous
}

$projects = @(Get-ChildItem -LiteralPath $profileDir -Filter 'project-*.json' | ForEach-Object {
    Get-Content -LiteralPath $_.FullName -Raw -Encoding UTF8 | ConvertFrom-Json
})
$settings = Get-Content -LiteralPath (Join-Path $profileDir 'settings.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$orders = @($projects | Where-Object { $_.Path -eq $source })
if ($settings.Workspace -ne $source -or !$settings.DarkMode -or $orders.Count -ne 1 -or
    $orders[0].ProjectDraft -ne $draft -or $orders[0].Page -ne 'home' -or
    ($projects | Where-Object { $_.Usage.Count -gt 0 -or $_.ProjectTasks.Count -gt 0 }) -or
    ($steps | Where-Object { !$_.Responsive }) -or
    (Get-FileHash -LiteralPath $sample -Algorithm SHA256).Hash -ne $digest) {
    throw "Unexpected profile or project changes. See $base"
}
$result = [ordered]@{ Product=$version; Steps=$steps; OfflineExample=$observed; Usage=0; ProjectTasks=0; DraftRestored=$true; DarkMode=$true; SourceUnchanged=$true; ExitCode=0 }
$result | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $base 'smoke.json') -Encoding UTF8
Write-Output (Join-Path $base 'smoke.json')
