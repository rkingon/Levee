#!/usr/bin/env bash
# Pulls the images a job's suites start, and Testcontainers' reaper, before the suites run. Testcontainers pulls a missing
# image from inside the test process and reports a pull the registry fails mid-stream as done, so every fixture then fails
# with "No such image" and the registry's reason is lost. Cached here, the suites never pull, and a pull that won't come
# fails this step with the registry's own error.
set -uo pipefail

# The reaper's image is the one the restored Testcontainers names, so a bump of the package can't leave it unpulled.
dotnet restore src/Levee.Testing --verbosity quiet || exit 1
package=$(jq -r '(.packageFolders | keys[0]) + (.libraries | to_entries[] | select(.key | startswith("Testcontainers/")) | .value.path)' \
  src/Levee.Testing/obj/project.assets.json)
dll=$(find "$package/lib" -name Testcontainers.dll | head -n 1)
ryuk=$(strings -el "$dll" | grep -m 1 '^testcontainers/ryuk:')
if [ -z "$ryuk" ]; then
  echo "::error::No testcontainers/ryuk image named in ${dll:-$package}: name the reaper's image here as Testcontainers now does."
  exit 1
fi

for image in "$@" "$ryuk"; do
  for attempt in 1 2 3 4; do
    docker pull --quiet "$image" && continue 2
    if [ "$attempt" -lt 4 ]; then
      delay=$((5 * 3 ** (attempt - 1)))
      echo "Pulling $image failed (attempt $attempt of 4); again in ${delay}s."
      sleep "$delay"
    fi
  done
  echo "::error::Couldn't pull $image after 4 attempts; the registry's error is above."
  exit 1
done
