#!/usr/bin/env bash
# How far the working tree is from the testing branch, part by part (docs/PORTING-TO-MAIN.md).
# Run it on the porting branch. It changes nothing: it stages into a temporary index.
#   bash <(git show testing:scripts/port-check.sh)          what is left, grouped by part
#   bash <(git show testing:scripts/port-check.sh) 4        files of part 4
#   bash <(git show testing:scripts/port-check.sh) 4 -p     ... with the full diff
# In the output, "+" lines are in testing and missing here; "-" lines are here and not in testing.
set -euo pipefail
ref=${PORT_REF:-testing}
cd "$(git rev-parse --show-toplevel)"

N=Assets/Scripts/Networking
S=Assets/Scripts
# doneN: must equal $ref once part N is in.  laterN: changed in part N, finished in a later part.
done1=(.gitattributes .gitignore Packages ProjectSettings Assets/Plugins)
done2=(ArtSource Assets/Art Assets/Art.meta Assets/Audio Assets/Audio.meta Assets/Prefabs
       $S/Visuals $S/Visuals.meta ":(exclude)$S/Visuals/GameSounds.cs" $S/WalkableMap.cs
       $S/AutoDestroy.cs $S/AutoDestroy.cs.meta $S/LockRotation.cs $S/LockRotation.cs.meta
       $N/NetworkShootReceiver.cs)
later2=($S/PlayerMovement.cs $S/ZombieHealth.cs $S/Visuals/GameSounds.cs Assets/Scenes)
done3=($S/UI $S/UI.meta Assets/UI Assets/UI.meta $S/Visuals/GameSounds.cs Assets/Scenes
       $S/InputSampler.cs $S/DebugConsole.cs $S/LocalPlayerHealthUI.cs $S/LocalPlayerHealthUI.cs.meta
       $N/NetworkTestUI.cs $N/NetworkTestUI.cs.meta $N/ServerBrowserUI.cs $N/ServerBrowserUI.cs.meta
       $N/SimpleGameStarter.cs $N/SimpleGameStarter.cs.meta $N/GameSession.cs.meta)
later3=($N/GameSession.cs)
done4=($N/Messages $N/MessageSerializer.cs $N/NetworkMessage.cs $N/ScoreBoard.cs $N/ScoreBoard.cs.meta
       $N/ZombieSpawner.cs $N/PeerInfo.cs $N/HostQualityMonitor.cs $N/LanDiscovery.cs
       $N/Online.meta $N/Online/OnlineProtocol.cs $N/Online/OnlineProtocol.cs.meta
       $S/PlayerHealth.cs $S/PlayerMovement.cs $S/ZombieHealth.cs)
later4=($N/NetworkManager.cs $N/NetworkConfig.cs Assets/NetworkConfig.asset $N/GameSession.cs)
done5=(Server Tools/NatTestbed $N/Online/RelayLayer.cs $N/Online/RelayLayer.cs.meta)
done6=($N/NetworkManager.cs $N/NetworkConfig.cs Assets/NetworkConfig.asset $N/GameSession.cs
       $N/Metrics.cs $N/Metrics.cs.meta $N/Online/OnlineLobby.cs $N/Online/OnlineLobby.cs.meta)
done7=(infra scripts/deploy-server.sh scripts/save-logs.sh .github NETWORKING-WALKTHROUGH.md docs/thesis)
# Kept on testing only.
testing_only=(CLAUDE.md docs/PORTING-TO-MAIN.md scripts/port-check.sh)

note2="PlayerMovement/ZombieHealth: the kill-credit lines come in part 4. GameSounds: the music line and the scene come in part 3."
note3="GameSession.cs is a stand-in until part 6."
note4="NetworkManager, NetworkConfig (+asset) and GameSession: the online lines come in part 6."

tmp=$(mktemp)
trap 'rm -f "$tmp"' EXIT
cp "$(git rev-parse --git-dir)/index" "$tmp"
export GIT_INDEX_FILE=$tmp
git -c core.safecrlf=false add -A -- .
diff() { git diff -R --cached --no-renames "$@"; }

if [ $# -eq 0 ]; then
    echo "Differences from $ref (A = missing here, D = should be deleted, M = differs)"
    left=0
    excl=()
    for n in 1 2 3 4 5 6 7; do
        declare -n d=done$n
        for p in "${d[@]}"; do [[ $p == :* ]] || excl+=(":(exclude)$p"); done
        out=$(diff --name-status "$ref" -- "${d[@]}")
        if [ -n "$out" ]; then echo; echo "== part $n"; echo "$out"; left=1; fi
    done
    for p in "${testing_only[@]}"; do excl+=(":(exclude)$p"); done
    out=$(diff --name-status "$ref" -- . "${excl[@]}")
    if [ -n "$out" ]; then echo; echo "== in no part (new bug fix? add it to a part or to testing)"; echo "$out"; left=1; fi
    [ $left -eq 0 ] && echo "Nothing left: the working tree matches $ref."
    exit 0
fi

n=$1; shift
declare -n d=done$n
echo "== part $n: must equal $ref"
diff --stat=120 "$@" "$ref" -- "${d[@]}"
if declare -p later$n >/dev/null 2>&1; then
    declare -n l=later$n
    declare -n msg=note$n
    echo; echo "== part $n: expected to still differ ($msg)"
    diff --stat=120 "$@" "$ref" -- "${l[@]}"
fi
