include "published-by";

# Staging always uses the current policy. Published versions keep exactly their recorded inventory.
def staged_component($name; $version):
  .components[$name]
  | if .publishes == "archives" then .targets |= map(select(published_by($version))) else . end;

def release_component($name; $version):
  def distinct_names:
    type == "array" and length > 0 and all(.[]; type == "string" and length > 0) and unique == sort;

  .components[$name] as $component
  | [.published[] | select(.component == $name and .version == $version)] as $records
  | if ($records | length) == 0 then staged_component($name; $version)
    elif ($records | length) != 1 then error("duplicate published record for \($name) \($version)")
    else
      $records[0] as $release
      | if ($release.rids | distinct_names | not) then
          error("\($name) \($version) needs distinct published RIDs")
        elif $component.publishes == "packages" and
          ($release.provenance != true or ($release.package_kinds | type) != "object"
           or ($release.package_kinds | keys) != ($release.rids | sort)) then
          error("\($name) \($version) needs attestation and package kinds for exactly its published RIDs")
        else . end
      | $component
      # A version published before the Claude Desktop extension has none.
      | .desktop_extension = ($release.desktop_extension == true)
      | .targets = [
          $release.rids[] as $rid
          | [$component.targets[] | select(.rid == $rid)]
          | if length == 1 then .[0] else error("\($name) \($version) needs one target for \($rid)") end
          | if $component.publishes == "packages" then
              # A RID can gain packages without changing the target list.
              $release.package_kinds[$rid] as $kinds
              | if ($kinds | distinct_names | not) then
                  error("\($name) \($version) needs distinct package kinds for \($rid)")
                else . end
              | .packages |= [
                  . as $available
                  | $kinds[] as $kind
                  | [$available[] | select(.kind == $kind and .internal == false)]
                  | if length == 1 then .[0] else error("\($name) \($version) needs one public \($kind) for \($rid)") end
                ]
            else . end
        ]
    end;
