#!/usr/bin/env bash
# Shows off Bash in SpecOps: parameters, output streams, progress, result rows and cancellation.
#
# Parameters are PARAM_<Name> environment variables (always text: numbers, true/false, ISO dates). The run context is
# in SPECOPS_USER, SPECOPS_CLIENT_IP, SPECOPS_RUN_ID, SPECOPS_SCRIPT_ID and SPECOPS_SCRIPT_NAME.
set -euo pipefail
source specops.sh

message="$PARAM_Message"
count="${PARAM_Count-3}"

information "Hello $SPECOPS_USER! This is run $SPECOPS_RUN_ID from $SPECOPS_CLIENT_IP."
information "Bash $BASH_VERSION on $(uname -s) $(uname -r)."

for ((i = 1; i <= count; i++)); do
    progress "Demo" "Step $i of $count" $((i * 100 / count))
    echo "[$i/$count] $message"
    sleep 0.4
done

if [[ -n ${PARAM_When-} ]]; then
    echo "When: $PARAM_When"
fi
if [[ -n ${PARAM_Environment-} ]]; then
    echo "Environment: $PARAM_Environment"
fi

warning "This is a warning."
verbose "This is verbose output."
debug "This is debug output."
echo "stderr shows as information." >&2

# Rows for the Results view (sortable, and exportable as CSV or JSON).
result --type Environment Name Bash Value "$BASH_VERSION"
result --type Environment Name System Value "$(uname -s) $(uname -r)"
result --type Environment Name Machine Value "$(uname -m)"

# Files written to $SPECOPS_OUTPUT_DIR can be downloaded from the run page.
printf 'Name,Value\nBash,%s\nMachine,%s\n' "$BASH_VERSION" "$(uname -m)" >"${SPECOPS_OUTPUT_DIR:-.}/environment.csv"

if [[ ${PARAM_IncludeErrors-false} == true ]]; then
    error "A reported error: the script keeps going, and the run finishes as completed with errors."
fi

delay="${PARAM_DelaySeconds-5}"
information "Sleeping $delay seconds so you can try Cancel..."
sleep "$delay"
echo "Done."
