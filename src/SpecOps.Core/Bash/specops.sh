# SpecOps helper for Bash scripts: output SpecOps shows in its own way. Load it with:
#
#   source specops.sh
#
#   echo "Hello $PARAM_Name"                  # Output (parameters are PARAM_<Name> environment variables)
#   warning "Disk is nearly full"             # Warning (and information, verbose, debug, error)
#   progress "Copying" "file 3 of 10" 30      # Progress: activity, status, percent
#   result Name alpha Size 42                 # a row for the Results view and CSV/JSON export
#   result '{"Name": "beta", "Size": 7}'      # ... or a JSON object (one per call, e.g. from jq -c)
#   result --type Disk Name sda Free 12       # rows are grouped into one table per type
#
# The run context is in SPECOPS_RUN_ID, SPECOPS_SCRIPT_ID, SPECOPS_SCRIPT_NAME, SPECOPS_USER and SPECOPS_CLIENT_IP.
# Files written to "$SPECOPS_OUTPUT_DIR" can be downloaded from the run page.
# Anything written to stderr shows as Information. A non-zero exit code fails the run; error() marks it "completed
# with errors". Run outside SpecOps (no SPECOPS_RUN_ID), these print plain text instead.

# A JSON string, quoted. Values only ever go into JSON this way, never into code.
__specops_json() {
    local s=$1
    s=${s//\\/\\\\}
    s=${s//\"/\\\"}
    s=${s//$'\n'/\\n}
    s=${s//$'\r'/\\r}
    s=${s//$'\t'/\\t}
    printf '"%s"' "$s"
}

# Lines starting with the record separator go to SpecOps instead of the Output stream.
__specops_emit() {
    local kind=$1 fields=$2 text=$3
    if [[ -n ${SPECOPS_RUN_ID-} ]]; then
        printf '\036SPECOPS {"kind":"%s"%s}\n' "$kind" "$fields"
    else
        printf '%s: %s\n' "$(printf '%s' "$kind" | tr '[:lower:]' '[:upper:]')" "$text"
    fi
}

__specops_message() {
    local kind=$1
    shift
    __specops_emit "$kind" ",\"text\":$(__specops_json "$*")" "$*"
}

warning() { __specops_message warning "$@"; }
information() { __specops_message information "$@"; }
verbose() { __specops_message verbose "$@"; }
debug() { __specops_message debug "$@"; }

# Reports an error without stopping the script; the run finishes as "completed with errors".
error() { __specops_message error "$@"; }

# progress ACTIVITY [STATUS] [PERCENT]
progress() {
    local activity=${1-} status=${2-} percent=${3-}
    local fields=",\"activity\":$(__specops_json "$activity"),\"status\":$(__specops_json "$status")"
    if [[ $percent =~ ^[0-9]+([.][0-9]+)?$ ]]; then
        fields+=",\"percent\":$percent"
    fi
    __specops_emit progress "$fields" "$activity${status:+: $status}${percent:+ ($percent%)}"
}

# result [--type TYPE] NAME VALUE [NAME VALUE...]
# result [--type TYPE] '{"Name": "value", ...}'
result() {
    local type=Object row
    if [[ ${1-} == --type ]]; then
        type=${2-Object}
        shift 2
    fi

    if [[ $# -eq 1 && $1 == \{* ]]; then
        row=$1
    else
        if (($# % 2 != 0)); then
            echo "result: expected NAME VALUE pairs or one JSON object" >&2
            return 1
        fi
        row="{"
        while (($# > 0)); do
            [[ $row == "{" ]] || row+=","
            row+="$(__specops_json "$1"):$(__specops_json "$2")"
            shift 2
        done
        row+="}"
    fi

    __specops_emit result ",\"type\":$(__specops_json "$type"),\"row\":$row" "$row"
}
