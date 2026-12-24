<#
.SYNOPSIS
Compare local M2-a catalog access sites against the reviewed game build.
.EXAMPLE
.\InspectBindings.ps1 -Game $env:RAVENFIELD_DIR | ConvertFrom-Json
.DESCRIPTION
Read-only. Emits JSON to stdout. Rejects other module IDs. Direct IL access
does not cover native code, reflection or plugins outside Assembly-CSharp.
#>
[CmdletBinding()]
param([string]$Game = $env:RAVENFIELD_DIR)
$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($Game)) { throw 'Supply -Game or RAVENFIELD_DIR.' }
$Game = (Resolve-Path -LiteralPath $Game).ProviderPath
$cecil = Join-Path $Game 'BepInEx\core\Mono.Cecil.dll'
$gameAssembly = Join-Path $Game 'ravenfield_Data\Managed\Assembly-CSharp.dll'
foreach ($file in $cecil,$gameAssembly) {
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing local dependency $([IO.Path]::GetFileName($file))" }
}
$supported = @([guid]'01e42e23-7b0e-4530-876b-1f40739138ce', [guid]'49372f45-3773-4e55-a091-fa5215583be0', [guid]'e9c0a21d-9f40-4f07-af1b-577b1501dd83')
$fields = @{
    'WeaponManager/WeaponEntry::prefab' = 'prefab'
    'WeaponManager/WeaponEntry::uiSprite' = 'uiSprite'
    'WeaponManager::allWeapons' = 'allWeapons'
    'WeaponContentMod::weaponEntries' = 'weaponEntries'
    'ModInformation::weaponContentMods' = 'weaponContentMods'
}

# Each row is a checked field, access kind, owner and method, review class
# and one or more offsets. "proxy" means the listed Lua proxy reaches a
# wrapper. "extra" identifies an additional consumer to audit, not a patch.
$baseline = @'
prefab Ldfld Actor::SpawnWeapon listed 0004 001d
prefab Ldfld ActorImposter::EquipWeaponEntry extra 0004 0013
prefab Ldfld ProjectilePoolManager::AnalyzeWeaponEntries extra 0011
prefab Ldfld WeaponManager::Awake builtIn 0041
prefab Ldfld WeaponManager::AssignAutomaticTag extra 0007
prefab Ldfld WeaponManager/WeaponEntry::UpdateUiSpriteFromPrefab extra 0002
prefab Ldfld WeaponManager/WeaponEntry::GenerateMainWeaponRole extra 0002
prefab Ldfld WeaponPickup::Start extra 0017
prefab Ldfld PreviewTeam::UpdateWeaponEntry listed 0029
prefab Ldfld ModManager::PreprocessWeaponEntryPrefab registration 000c 001c
prefab Ldfld ModManager::WeaponEntryIsOk registration 0001 000f 0063
prefab Ldfld WeaponContentMod/<GetPrefabs>d__1::MoveNext extra 0049
prefab Ldfld LoadoutUi::UpdateLoadoutButton extra 0040
prefab Ldfld Lua.Wrapper.WWeaponEntry::GetPrefab proxy 0001
prefab Ldfld Lua.Wrapper.WWeaponEntry::GetPrefabWeapon proxy 0001
prefab Ldfld Lua.Wrapper.WWeaponEntry::InstantiateImposter proxy 0001
prefab Ldfld Ravenfield.Mods.Data.DataContainer/<GetPrefabs>d__85::MoveNext extra 00b7
prefab Ldfld Ravenfield.Trigger.TriggerEquipWeapon::SetModContentInfo extra 000d
prefab Ldfld Ravenfield.Trigger.TriggerEquipWeapon::RunSanityCheck extra 000f 0031
prefab Ldfld Ravenfield.Trigger.TriggerEquipWeapon/<GetPrefabs>d__3::MoveNext extra 002c
uiSprite Stfld WeaponManager/WeaponEntry::UpdateUiSpriteFromPrefab registration 0011
uiSprite Ldfld WeaponEntryObject::LoadImageAndData extra 000d 0021
uiSprite Ldfld WeaponSelectionUi::AddWeaponToTag extra 0228
uiSprite Ldfld Lua.Wrapper.WWeaponEntry::GetUiSprite extra 0001
allWeapons Ldfld SerializedTeamInfo::Deserialize configuration 000b
allWeapons Ldfld TeamInfo::AddDefaultWeapons configuration 0005
allWeapons Ldfld TeamInfo::AddAllWeapons configuration 0005
allWeapons Ldfld TeamInfo::AddDefaultWeaponsOfMod configuration 0005
allWeapons Ldfld WeaponManager::CalculateWeaponNameHashes registration 0001
allWeapons Ldfld WeaponManager::SortWeaponEntries registration 0001 005c
allWeapons Ldfld WeaponManager::AddWeaponEntryIfNotAlreadyAdded registration 0005 0028
allWeapons Stfld WeaponManager::ClearContentModWeapons reset 0038
allWeapons Ldfld WeaponManager::GetWeaponEntriesOfSlot configuration 000b
allWeapons Ldfld WeaponManager::GetWeaponEntryByName configuration 0016
allWeapons Ldfld WeaponManager::GetWeaponTagDictionary configuration 0020
allWeapons Ldfld PreviewTeam::UpdateWeapons configuration 002b
allWeapons Ldfld InstantActionConfigMenu::IsDefaultTeamDirty configuration 0065
allWeapons Ldfld WeaponPicker::GetCustomEntries configuration 0005
allWeapons Ldfld WeaponSwitch::OnEnable configuration 009b
allWeapons Ldfld WeaponSwitch::SetTeam configuration 002d
allWeapons Ldfld ModManager::LoadWeaponContent registration 002c
allWeapons Ldfld SecretWeaponTrigger::Start extra 0023
allWeapons Ldfld sswt::Start extra 0023
allWeapons Ldfld sswt::UnlockEntry extra 0010
allWeapons Ldfld LoadoutUi::LoadSlotEntry extra 001d 0097
allWeapons Ldfld Lua.Wrapper.WWeaponManager::get_allWeapons extra 0005
weaponContentMods Stfld ModInformation::.ctor/1 registration 0018
weaponContentMods Stfld ModInformation::.ctor/2 registration 0018
weaponContentMods Ldfld ModInformation::TryResolveWeaponByName extra 0018
weaponContentMods Ldfld ModInformation::HasWeaponContentMods extra 0001
weaponContentMods Ldfld ModManager::LoadModContentFromObject registration 007a
weaponEntries Ldfld ModInformation::TryResolveWeaponByName extra 002c
weaponEntries Ldfld ModManager::LoadWeaponContent registration 0001
weaponEntries Ldfld WeaponContentMod/<GetPrefabs>d__1::MoveNext extra 0022
'@
$expected = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
foreach ($line in $baseline.Trim() -split '\r?\n') {
    $field,$access,$caller,$category,$offsets = $line.Split(' ')
    foreach ($offset in $offsets) { $expected.Add("$field $access $caller IL_$offset", $category) }
}

Add-Type -Path $cecil
$assembly = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($gameAssembly)
try {
    $module = $assembly.MainModule
    if ($module.Mvid -notin $supported) { throw "Unreviewed Assembly-CSharp module $($module.Mvid). Expected $supported." }
    $rows = [Collections.Generic.List[object]]::new()
    foreach ($type in $module.GetTypes()) {
        foreach ($method in $type.Methods) {
            if (!$method.HasBody) { continue }
            foreach ($instruction in $method.Body.Instructions) {
                $op = $instruction.Operand
                if ($op -isnot [Mono.Cecil.FieldReference]) { continue }
                $name = $fields[$op.DeclaringType.FullName + '::' + $op.Name]
                if (!$name) { continue }
                $caller = $type.FullName + '::' + $method.Name
                if ($method.IsConstructor) { $caller += '/' + $method.Parameters.Count }
                $access = $instruction.OpCode.Code.ToString()
                $offset = 'IL_{0:x4}' -f $instruction.Offset
                $key = "$name $access $caller $offset"
                $known = $expected.ContainsKey($key)
                $category = if ($known) { $expected[$key] } else { 'unknown' }
                if ($known) { [void]$expected.Remove($key) }
                $rows.Add([ordered]@{
                    member = $op.FullName
                    field = $name
                    access = $access
                    method = $method.FullName
                    offset = $offset
                    category = $category
                    extraReview = ($category -in 'extra','unknown')
                    unexpected = !$known
                })
            }
        }
    }
    $missing = @($expected.Keys | Sort-Object)
    $new = @($rows | Where-Object { $_.unexpected })
    $reads = @($rows | Where-Object { $_.field -eq 'prefab' -and $_.access -eq 'Ldfld' })
    [ordered]@{
        schema = 1
        mvid = $module.Mvid.ToString()
        scope = 'Assembly-CSharp direct catalog field references only'
        changed = ($missing.Count -gt 0 -or $new.Count -gt 0)
        missing = $missing
        unexpectedCount = $new.Count
        prefabReads = $reads.Count
        prefabMethods = @($reads | ForEach-Object { $_.method } | Sort-Object -Unique).Count
        extraReviewSites = @($rows | Where-Object { $_.extraReview }).Count
        sites = $rows.ToArray()
    } | ConvertTo-Json -Depth 5
}
finally { $assembly.Dispose() }
