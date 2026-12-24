#!/usr/bin/env bash
set -euo pipefail

if [[ ${EVENT_NAME:-} != pull_request ]]; then
    printf 'The guarded integration gate does not apply to this event.\n'
    exit 0
fi
if [[ ${IS_DRAFT:-false} == true ]]; then
    printf 'Error: a draft pull request has no guarded integration evidence.\n' >&2
    exit 1
fi
if [[ ${SELECT_RESULT:-} != success ]]; then
    printf 'Error: the guarded integration selection ended as %s.\n' "${SELECT_RESULT:-missing}" >&2
    exit 1
fi
case ${GUARDED:-} in
    false)
        printf 'No guarded integration slices are affected; the integration gate passes.\n' ;;
    true)
        if [[ ${PARTS_RESULT:-} != success ]]; then
            printf 'Error: the guarded integration parts ended as %s; a part failed, was cancelled or did not run.\n' "${PARTS_RESULT:-missing}" >&2
            exit 1
        fi
        printf 'All guarded integration parts succeeded.\n' ;;
    *)
        printf 'Error: the guarded integration selection reported no result.\n' >&2
        exit 1 ;;
esac
