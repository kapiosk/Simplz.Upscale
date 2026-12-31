#!/usr/bin/env bash
# Runs every test at the same time, each on a throwaway copy of its own, and removes the copies afterwards.
# Usage: bash tests/run.sh [nobackup]     Needs Docker, Python 3, FFmpeg and the .NET 11 SDK. It never touches a real installation:
# the copies are the Compose projects upscaletest-*, on ports 8496 to 8499. Full output is in work/test/*.log.
cd "$(dirname "$0")/.." || exit 1
out=work/test; mkdir -p $out; rm -f $out/*.log
python=$(command -v python3 >/dev/null && python3 -c '' 2>/dev/null && echo python3 || echo python)

settings() { # name, extra lines
    for key in DB_PASSWORD SETUP_CODE WORKER_TOKEN STORAGE_S3_ACCESS_KEY STORAGE_S3_SECRET_KEY; do
        echo "$key=$($python -c 'import secrets; print(secrets.token_hex(16))')"
    done > $out/$1.env
    printf 'FORM_POSTS_PER_MINUTE=60\n%b' "$2" >> $out/$1.env
}
value() { grep "^$2=" $out/$1.env | cut -d= -f2; }

web() { # name, port, test, extra argument for it, compose files
    local name=$1 port=$2 test=$3 own=$4; shift 4
    local compose=(docker compose -p upscaletest-$name --env-file $out/$name.env "$@")
    "${compose[@]}" down -v >/dev/null 2>&1
    if "${compose[@]}" up -d --build >$out/$name-build.log 2>&1; then
        for _ in $(seq 60); do curl -sf 127.0.0.1:$port/health >/dev/null && break; sleep 1; done
        $python -X utf8 tests/$test.py http://localhost:$port $(value $name SETUP_CODE) $(value $name WORKER_TOKEN) http://localhost:$((port + 100)) $own >$out/$name.log 2>&1 || touch $out/$name.failed
        "${compose[@]}" logs web >$out/$name-app.log 2>&1
    else touch $out/$name.failed; tail -20 $out/$name-build.log >$out/$name.log; fi
    "${compose[@]}" down -v --rmi local >/dev/null 2>&1
}

rm -f $out/*.failed
settings s3 'PORT=8497\nFAKES_PORT=8597\nCOMPOSE_PROFILES=local-bucket\n'
settings azure 'PORT=8498\nFAKES_PORT=8598\nCOMPOSE_PROFILES=\n'
settings projects 'PORT=8496\nFAKES_PORT=8596\nCOMPOSE_PROFILES=local-bucket\n'
settings backup ''
web s3 8497 e2e "" -f compose.yaml -f tests/compose.fakes.yaml &
web projects 8496 projects "" -f compose.yaml -f tests/compose.fakes.yaml &
web azure 8498 e2e own -f compose.yaml -f tests/compose.azure.yaml -f tests/compose.fakes.yaml &
[ "$1" = nobackup ] || { $python -X utf8 tests/backup.py $out/backup.env >$out/backup.log 2>&1 || touch $out/backup.failed; } &
dotnet run --project tests/Cars -c Release >$out/cars.log 2>&1 || touch $out/cars.failed &
wait

for name in cars projects s3 azure backup; do
    [ -f $out/$name.log ] || continue
    echo "== $name: $(grep -c '^PASS' $out/$name.log) passed$([ -f $out/$name.failed ] && echo ', FAILED')"
    grep -v '^PASS' $out/$name.log | cut -c1-900 | tail -15
done
! ls $out/*.failed >/dev/null 2>&1
