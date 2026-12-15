# Run only after the complete Windows build and tests on the default branch.
# A draft is made public only when the uploaded asset's server-side digest matches.
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:GITHUB_REF -cne 'refs/heads/main' -or
    $env:GITHUB_REPOSITORY -cne 'Akz-Chie13/GTNH-Client-Migrator' -or
    $env:GITHUB_SHA -cnotmatch '^[0-9a-f]{40}$' -or !$env:GH_TOKEN) {
    throw 'Only the main release workflow can publish this application.'
}

$root = Split-Path -Parent $PSScriptRoot
[xml]$manifest = Get-Content -Raw -LiteralPath (Join-Path $root 'src/app.manifest')
$version = [version]$manifest.assembly.assemblyIdentity.version
if ($version.Revision -ne 0 -or $version.ToString(3) -notmatch '^\d{1,4}\.\d{1,4}\.\d{1,4}$') {
    throw 'Expected a stable major.minor.patch.0 version.'
}
$tag = 'v' + $version.ToString(3)
$name = 'GTNH-Client-Migrator.exe'
$exe = Get-Item -LiteralPath (Join-Path $root "dist/$name")
$numbered = Join-Path $root "dist/GTNH-Client-Migrator-$($version.ToString(3)).exe"
$sha = (Get-FileHash -LiteralPath $exe.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
$identity = [Reflection.AssemblyName]::GetAssemblyName($exe.FullName)
if ($identity.Name -cne 'GTNH-Client-Migrator' -or $identity.Version -ne $version -or
    [version]$exe.VersionInfo.FileVersion -ne $version -or $exe.Length -gt 16MB -or
    (Get-FileHash -LiteralPath $numbered -Algorithm SHA256).Hash -ne $sha) {
    throw 'The version, size or digest of the portable build is incorrect.'
}

$api = "https://api.github.com/repos/$env:GITHUB_REPOSITORY"
$headers = @{
    'Authorization' = "Bearer $env:GH_TOKEN"
    'Accept' = 'application/vnd.github+json'
    'X-GitHub-Api-Version' = '2026-03-10'
}
$common = @{ Headers = $headers; MaximumRedirection = 0; TimeoutSec = 90 }
$main = Invoke-RestMethod @common -Uri "$api/git/ref/heads/main"
if ($main.object.sha -cne $env:GITHUB_SHA) { throw 'Main has advanced. Skipping a stale release.' }
$tags = Invoke-RestMethod @common -Uri "$api/git/matching-refs/tags/$tag"
if (@($tags | Where-Object { $_.ref -ceq "refs/tags/$tag" }).Count) {
    throw "Tag $tag already exists. Published versions are never overwritten."
}
$existing = Invoke-RestMethod @common -Uri "$api/releases?per_page=100"
foreach ($release in $existing) {
    if ($release.tag_name -ceq $tag) { throw "Release or draft $tag already exists." }
    if (!$release.prerelease -and !$release.draft -and $release.tag_name -cmatch '^v(\d+\.\d+\.\d+)$' -and
        [version]($Matches[1] + '.0') -ge $version) {
        throw "A newer release already exists."
    }
}

$notesFile = Join-Path $root "docs/releases/$tag.md"
$notes = if (Test-Path -LiteralPath $notesFile) { (Get-Content -LiteralPath $notesFile -Raw -Encoding utf8).Trim() }
         else { "GTNH Client Migrator $tag" }
$notes += "`n`n下载 **$name** 即可运行。适用于 Windows 10 / 11 和 .NET Framework 4.8。`n`nSHA-256  $sha"
$payload = @{
    tag_name = $tag
    target_commitish = $env:GITHUB_SHA
    name = "GTNH Client Migrator $tag"
    body = $notes
    draft = $true
    prerelease = $false
} | ConvertTo-Json -Compress
$draft = Invoke-RestMethod @common -Uri "$api/releases" -Method Post -ContentType 'application/json; charset=utf-8' -Body $payload
if (!$draft.draft -or $draft.tag_name -cne $tag -or !$draft.id) { throw 'Unexpected draft release.' }
$id = [long]$draft.id
$upload = "https://uploads.github.com/repos/$env:GITHUB_REPOSITORY/releases/$id/assets?name=$name"
$asset = Invoke-RestMethod @common -Uri $upload -Method Post -ContentType 'application/octet-stream' -InFile $exe.FullName
if ($asset.name -cne $name -or $asset.state -cne 'uploaded' -or $asset.size -ne $exe.Length -or
    $asset.digest -cne "sha256:$sha") {
    throw 'GitHub did not confirm the exact EXE. The release remains a draft.'
}
$published = Invoke-RestMethod @common -Uri "$api/releases/$id" -Method Patch -ContentType 'application/json' -Body '{"draft":false,"make_latest":"true"}'
if ($published.draft -or $published.prerelease -or $published.tag_name -cne $tag -or
    $published.assets.Count -ne 1 -or $published.assets[0].digest -cne "sha256:$sha" -or
    $published.assets[0].browser_download_url -cne "https://github.com/$env:GITHUB_REPOSITORY/releases/download/$tag/$name") {
    throw 'Unexpected release metadata. Check the published release.'
}
Write-Output "Published $($published.html_url)  SHA-256 $sha"
