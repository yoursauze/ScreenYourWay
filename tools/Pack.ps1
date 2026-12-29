# Run in a clean checkout after the QA pass. No upload or tag creation.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    function Invoke-Checked([string]$Tool, [string[]]$Arguments) {
        & $Tool @Arguments
        if ($LASTEXITCODE) { throw "$Tool failed ($LASTEXITCODE)" }
    }
    function Assert-CleanTree {
        $changes = git status --porcelain --untracked-files=normal
        if ($LASTEXITCODE -or $changes) { throw 'Use a clean checkout of the reviewed commit.' }
    }
    Assert-CleanTree
    $commit = git rev-parse --verify HEAD
    if ($LASTEXITCODE) { throw 'Missing HEAD' }
    $project = 'screen-editor/source/ScreenEditor.csproj'
    $version = ([xml](Get-Content $project -Raw -Encoding UTF8)).Project.PropertyGroup.Version
    if ($version -notmatch '^\d+\.\d+\.\d+(-[a-zA-Z0-9.-]+)?$') { throw 'Unexpected release version' }
    $manifest = [xml](Get-Content 'screen-editor/source/app.manifest' -Raw -Encoding UTF8)
    $winVersion = ($version -split '-', 2)[0] + '.0'
    if ($manifest.assembly.assemblyIdentity.version -cne $winVersion) {
        throw "Expected $winVersion in app.manifest"
    }
    foreach ($guide in 'README.md', 'screen-editor/README.md', 'screen-editor/source/README.txt',
                        'docs/START.md', 'docs/HELP.md', 'docs/DISPLAY-DEVELOPMENT.md', 'docs/VALIDATION.md',
                        'docs/SCENE-STUDIO.md') {
        $text = Get-Content -LiteralPath $guide -Raw -Encoding UTF8
        if ($text -cnotmatch ('(?<![\d.])' + [regex]::Escape($version) + '(?!\d|\.\d|-rc)')) {
            throw "Missing version $version in $guide"
        }
        foreach ($link in [regex]::Matches($text, '/ScreenYourWay/releases/(?:tag|download)/v([\w.-]+)|ScreenEditor-([\w.-]+)-(?:source|win-x64)\.zip')) {
            $linkedVersion = $link.Groups[1].Value + $link.Groups[2].Value
            if ($linkedVersion -cne $version) { throw "Stale release link or filename in $guide" }
        }
    }
    $prefix = "ScreenEditor-$version"
    $dir = Join-Path (Get-Location) "artifacts/$prefix-$($commit.Substring(0,8))"
    if (Test-Path -LiteralPath $dir) { throw "Output already exists: $dir" }
    $bin = Join-Path $dir 'app'
    $work = Join-Path $dir 'build'
    $zip = Join-Path $dir "$prefix-win-x64.zip"
    $source = Join-Path $dir "$prefix-source.zip"
    $options = @('--artifacts-path', $work, '--disable-build-servers', '-p:UseSharedCompilation=false')
    Invoke-Checked dotnet (@('restore', $project, '--locked-mode') + $options)
    Invoke-Checked dotnet (@('publish', $project, '-c', 'Release', '--no-restore', '-warnaserror',
        '-p:StudioCheck=false', '-o', $bin) + $options)

    foreach ($file in 'ScreenEditor.exe','ScreenEditor.dll','coreclr.dll','PresentationFramework.dll',
        'Studio-3D.cmd','SharpGLTF.Core.dll','docs/SCENE-STUDIO.md','docs/SCENE-NODES.md','docs/SCENE-PHYSICS.md',
        'Cadence.screenscene','Balance.screenscene','Regatta.screenscene','Eclipse.screenscene','Fjord.screenscene',
        'Rain.screenscene','Pulse.screenscene','Orbit.screenscene','Tide.screenscene',
        'raylib.dll','README.txt','LICENSE','LICENSE-Lucide.txt','THIRD-PARTY-NOTICES.md','docs/START.md',
        'docs/HELP.md','docs/BUILD.md','docs/VALIDATION.md','docs/DISPLAY-DEVELOPMENT.md','assets/live-scenes/jungle/base.png','presentmon/LICENSE.txt',
        'licenses/Mono.txt','licenses/raylib.txt','licenses/raylib-cs.txt','licenses/MPL-2.0.txt',
        'licenses/desktop.txt','licenses/dotnet.txt','licenses/dotnet-notices.txt','licenses/HidSharp.txt',
        'licenses/system-management-notices.txt','licenses/system-ports-notices.txt') {
        if (!(Test-Path -LiteralPath (Join-Path $bin $file) -PathType Leaf)) { throw "Missing $file" }
    }
    if ((Get-FileHash "$bin/presentmon/PresentMon-2.3.1-x64.exe").Hash -ne
         '364E5D98D4D134BD54DD25C22ED2CA2F4883F8BC3ED6502BEE0C151E3436D30C') { throw 'Unexpected PresentMon' }
    $files = Get-ChildItem -LiteralPath $bin -Force -File -Recurse
    if ($files | Where-Object { $_.Name -match '^(\.env|settings|display.*\.json)|\.(pdb|cs|pem|pfx|key|log|dmp|db|user)$' }) {
        throw 'Unexpected file in application directory'
    }
    # Keep local help and notices offline. Sources and test tools live in the tagged tree.
    $tree = "https://github.com/yoursauze/ScreenYourWay/blob/$commit"
    foreach ($guide in Get-ChildItem -LiteralPath "$bin/docs" -Filter '*.md' -File) {
        $text = [IO.File]::ReadAllText($guide.FullName)
        $text = $text.Replace('](../screen-editor/source/THIRD-PARTY-NOTICES.md)', '](../THIRD-PARTY-NOTICES.md)')
        $text = $text.Replace('](../screen-editor/', "]($tree/screen-editor/").Replace('](../tools/', "]($tree/tools/")
        [IO.File]::WriteAllText($guide.FullName, $text)
    }
    Assert-CleanTree
    if ((git rev-parse HEAD) -ne $commit) { throw 'HEAD changed during build' }
    Invoke-Checked git @('archive', '--format=zip', "--prefix=$prefix/", "--output=$source", $commit)
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($bin, $zip)
    Get-FileHash -Algorithm SHA256 -LiteralPath $zip,$source | Format-List Path,Hash
}
finally { Pop-Location }
