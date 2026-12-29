#!/usr/bin/env bash

# Usage: check-the-build-context.sh <app folder> [--publish] [--without <path inside it>]
# The app folder is the one holding config.yaml and Dockerfile, which is all the Supervisor gives the build.
# Every Dockerfile COPY source must be committed inside it. --publish replays the build stage without Docker, from
# nuget.org alone; --without drops a path to see it fail.

set -u

publish=0
without=""
app=""
while [ $# -gt 0 ]; do
	case "$1" in
		--publish) publish=1 ;;
		--without) without="$2"; shift ;;
		-*) printf 'Unknown argument %s.\n' "$1" >&2; exit 2 ;;
		*) app="$1" ;;
	esac
	shift
done

if [ ! -d "$app" ]; then
	printf 'Name the app folder.\n' >&2
	exit 2
fi

root="$(cd "$app" && git rev-parse --show-toplevel)" || exit 2
folder="$(cd "$app" && git rev-parse --show-prefix)"
folder="${folder%/}"

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
context="$work/context"
mkdir -p "$context"

# Tracked files only, as a clone holds them: no bin, no obj, nothing outside the folder.
(cd "$root" && git ls-files -z -- "${folder:-.}") | while IFS= read -r -d '' file; do
	inside="${file#"${folder:+$folder/}"}"
	mkdir -p "$context/$(dirname "$inside")"
	cp "$root/$file" "$context/$inside"
done

if [ -n "$without" ]; then
	rm -rf "${context:?}/$without"
	printf 'Removed from the export: %s\n' "$without"
fi

dockerfile="$context/Dockerfile"
if [ ! -f "$dockerfile" ]; then
	printf 'MISSING Dockerfile\n' >&2
	exit 1
fi

# One instruction per line: comments dropped, continuations joined.
instructions="$work/instructions"
sed 's/\r$//' "$dockerfile" | grep -v '^[[:space:]]*#' | sed -e ':a' -e '/\\$/N; s/\\\n[[:space:]]*/ /; ta' \
	| grep -v '^[[:space:]]*$' > "$instructions"

missing=0
stage=0
while IFS= read -r line; do
	read -r keyword rest <<< "$line"
	case "${keyword^^}" in
		FROM) stage=$((stage + 1)) ;;
		COPY|ADD)
			read -r -a words <<< "$rest"
			sources=()
			fromstage=0
			for word in "${words[@]}"; do
				case "$word" in
					--from=*) fromstage=1 ;;
					--*) ;;
					*) sources+=("$word") ;;
				esac
			done
			[ "$fromstage" -eq 1 ] && continue
			unset 'sources[${#sources[@]}-1]'
			for source in "${sources[@]}"; do
				if [ -e "$context/$source" ]; then
					printf 'found   stage %d  %s\n' "$stage" "$source"
				else
					printf 'MISSING stage %d  %s\n' "$stage" "$source"
					missing=$((missing + 1))
				fi
			done
			;;
	esac
done < "$instructions"

if [ "$missing" -gt 0 ]; then
	printf '%d COPY source(s) are not inside %s/.\n' "$missing" "$folder" >&2
	exit 1
fi
printf 'Every COPY source is inside %s/.\n' "$folder"

[ "$publish" -eq 1 ] || exit 0

# The build stage only: the first FROM to the second.
image="$work/image"
out="$work/app"
mkdir -p "$image" "$out"

# The SDK image knows nuget.org and nothing else, and starts with no package cache.
printf '<configuration><packageSources><clear /><add key="nuget.org" value="https://api.nuget.org/v3/index.json" /></packageSources></configuration>\n' > "$work/NuGet.Config"
export NUGET_PACKAGES="$work/packages"
current="$image"
stage=0
while IFS= read -r line; do
	read -r keyword rest <<< "$line"
	case "${keyword^^}" in
		FROM)
			stage=$((stage + 1))
			[ "$stage" -gt 1 ] && break
			;;
		WORKDIR)
			current="$image$rest"
			mkdir -p "$current"
			;;
		COPY)
			read -r -a words <<< "$rest"
			destination="${words[${#words[@]}-1]}"
			unset 'words[${#words[@]}-1]'
			for source in "${words[@]}"; do
				mkdir -p "$current/$destination"
				if [ -d "$context/$source" ]; then
					cp -r "$context/$source/." "$current/$destination"
				else
					cp "$context/$source" "$current/$destination"
				fi
			done
			;;
		RUN)
			command="${rest// \/app/ $out}"
			printf 'RUN %s\n' "$command"
			if ! (cd "$current" && bash -c "$command"); then
				printf 'The RUN step failed.\n' >&2
				exit 1
			fi
			;;
	esac
done < "$instructions"

status=0
for assembly in $(sed -n 's/^ENTRYPOINT.*"\([^"]*\)\.dll".*/\1/p' "$instructions"); do
	if [ -f "$out/$assembly.dll" ]; then
		printf 'published  %s.dll  %s bytes\n' "$assembly" "$(wc -c < "$out/$assembly.dll")"
	else
		printf 'NOT PUBLISHED  %s.dll\n' "$assembly"
		status=1
	fi
done
printf '%s files in the publish output.\n' "$(find "$out" -type f | wc -l)"
exit "$status"
