. "$PSScriptRoot\..\src\BuildInputs.ps1"
$testOptions = '/nologo', '/target:exe', '/codepage:65001'
$webRefs = @("/reference:$framework\System.Web.Extensions.dll")
$modelRefs = $webRefs + "/reference:$framework\System.Net.Http.dll"
$agentRefs = $modelRefs + @(
    "/reference:$framework\System.Drawing.dll",
    "/reference:$framework\System.Windows.Forms.dll",
    "/reference:$framework\WPF\WindowsBase.dll",
    "/reference:$framework\WPF\UIAutomationClient.dll",
    "/reference:$framework\WPF\UIAutomationTypes.dll"
)

function Get-TestSources([string]$Group) {
    $src = Join-Path $PSScriptRoot '..\src'
    $files = 'LocalVolume','LocalFileHandles'
    $tools = $files + @('AgentTools','AgentAudit','ToolApproval','TodoStore','LaunchPresets','FileRoots','FileTools')
    $model = $tools + @('PersonalityStore','PersonaMemory','PetEmotion','OutboundPolicy','PersonaModel')
    $desktop = $model + @('AppWindowSwitch','DesktopPerception')
    $names = switch ($Group) {
        'Todo' { $tools }
        'Reminders' { $files + @('ReminderLedger','ReminderTime') }
        'Weather' { 'OutboundPolicy','WeatherDirectory' }
        'Personality' { $model + @('ProactivePolicy','SystemEvent','FocusTaskRun') }
        'Desktop' { $desktop }
        'Agent' {
            $desktop + @('AppWindowMaximize','DesktopActions','DesktopExtendedActions','DesktopFileActions',
                'DesktopMediaActions','DesktopProcessActions','DesktopWebActions','AgentScheduler','AgentWorkflows',
                'AgentLoop','TaskVerification','AgentRuntime','PythonPlanner','AutonomousWatcher')
        }
        default { throw "Unknown test group: $Group" }
    }
    foreach ($name in $names) { Join-Path $src "$name.cs" }
    if ($Group -in @('Todo','Personality','Desktop','Agent')) { Get-ModuleSources Files }
    if ($Group -eq 'Agent') { Get-ModuleSources Infrastructure }
}

function Get-ModuleSources([string]$Name) {
    $dir = Join-Path $PSScriptRoot "..\src\Modules\$Name"
    Get-ChildItem -LiteralPath $dir -Recurse -File -Filter '*.cs' | ForEach-Object FullName
}
