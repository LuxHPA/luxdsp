# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

# What LuxDSP adds to its server, sourced by the packaging scripts of luxdesign: sox_ng2 of the same platform with its
# licenses, the license of Lua, and on FreeBSD the SQLite library.
# Environment:
#   SOX_NG2_VERSION  the sox_ng2 release, the latest one published on Codeberg by default

# Finds the sox_ng2 release and downloads its checksums.
# prepare_extras <work>
prepare_extras() {
  need curl md5sum
  sox_version=${SOX_NG2_VERSION:-$(curl -fsSL https://codeberg.org/api/v1/repos/sox_ng/sox_ng2/releases/latest |
    sed -n 's/.*"tag_name": *"sox_ng2-\([^"]*\)".*/\1/p')}
  [ -n "$sox_version" ] || fail "missing: the latest sox_ng2 release on Codeberg"
  echo "sox_ng2 $sox_version"
  sox_release="https://codeberg.org/sox_ng/sox_ng2/releases/download/sox_ng2-$sox_version"
  mkdir -p "$1/sox"
  curl -fsSL -o "$1/sox/md5sum" "$sox_release/md5sum"
}

# Puts sox_ng2 next to the server, its licenses and the address of its sources into doc/licenses/sox_ng2, the license of
# Lua, whose library the executable carries, into doc/licenses/lua, and on FreeBSD the SQLite library where .NET finds it.
# add_extras <work> <rid> <publish>
add_extras() {
  local work=$1 rid=$2 publish=$3 sox root asset exe=sox_ng2 tar
  case "$rid" in
    osx-*)     sox=macos-${rid#osx-} ;;
    win-*)     sox=windows-${rid#win-} ;;
    freebsd.*) sox=freebsd-x64 ;;
    *)         sox=$rid ;;
  esac
  root="sox_ng2-$sox_version-$sox"
  case "$sox" in
    windows-*) asset="$root.zip"; exe=sox_ng2.exe ;;
    *)         asset="$root.tar.gz" ;;
  esac
  # bsdtar reads the zip of Windows too; the build stage of the Docker image has GNU tar and the archives of Linux.
  tar=$(command -v bsdtar || command -v tar)
  (
    cd "$work/sox"
    [ -f "$asset" ] || curl -fsSLO "$sox_release/$asset"
    grep " $asset\$" md5sum | md5sum -c -
    rm -rf "${sox:?}"
    mkdir "$sox"
    "$tar" -xf "$asset" -C "$sox" --strip-components 1 "$root/bin/$exe" "$root/doc/COPYING" \
      "$root/doc/COPYING.LESSER" "$root/doc/copyright"
  )
  cp "$work/sox/$sox/bin/$exe" "$publish/$exe"
  mkdir -p "$publish/doc/licenses/sox_ng2"
  cp "$work/sox/$sox/doc/COPYING" "$work/sox/$sox/doc/COPYING.LESSER" "$work/sox/$sox/doc/copyright" \
    "$publish/doc/licenses/sox_ng2/"
  # Lua publishes its license as the comment that ends lua.h.
  mkdir -p "$publish/doc/licenses/lua"
  sed -n 's/^\* \{0,1\}//; /^Copyright/,$p' "$repo/../luxroonbroker/native/lua/lua.h" | sed '/^\**\/$/,$d' \
    > "$publish/doc/licenses/lua/LICENSE"
  if [ "$rid" = freebsd.15-x64 ]; then
    build_sqlite "$work/sqlite"
    cp "$work/sqlite/libe_sqlite3.so" "$publish/"
  fi
}

# Builds the SQLite library for FreeBSD, for which SQLitePCLRaw ships none, from the SQLite release that
# SQLitePCLRaw.lib.e_sqlite3 2.1.13 carries for the other platforms, 3.53.3, with the stub functions and the compile
# options of that build, as its own sqlite3_compileoption_get lists them.
# build_sqlite <folder>
build_sqlite() (
  need sha256sum cc
  sqlite_url=https://www.sqlite.org/2026/sqlite-amalgamation-3530300.zip
  sqlite_sha256=646421e12aac110282ef8cc68f1a62d4bb15fc7b8f09da0b53e29ee690500431
  stubs_url=https://raw.githubusercontent.com/ericsink/cb/cd2922b886/stubs/stubs.c
  stubs_sha256=8124ddae5e650078019fcf113c23c7ed6e1c8f7037b1a0e3c1e12e796e7f737e
  mkdir -p "$1"
  cd "$1"
  [ -f sqlite.zip ] || curl -fsSL -o sqlite.zip "$sqlite_url"
  [ -f stubs.c ] || curl -fsSL -o stubs.c "$stubs_url"
  printf '%s  sqlite.zip\n%s  stubs.c\n' "$sqlite_sha256" "$stubs_sha256" | sha256sum -c -
  bsdtar -xf sqlite.zip --strip-components 1 '*/sqlite3.c' '*/sqlite3.h'
  cc -m64 -msse4.2 -maes -shared -fPIC -O \
    -DSQLITE_DEFAULT_FOREIGN_KEYS=1 -DSQLITE_DQS=0 -DSQLITE_ENABLE_COLUMN_METADATA \
    -DSQLITE_ENABLE_FTS3_PARENTHESIS -DSQLITE_ENABLE_FTS4 -DSQLITE_ENABLE_FTS5 -DSQLITE_ENABLE_GEOPOLY \
    -DSQLITE_ENABLE_JSON1 -DSQLITE_ENABLE_MATH_FUNCTIONS -DSQLITE_ENABLE_PREUPDATE_HOOK -DSQLITE_ENABLE_RTREE \
    -DSQLITE_ENABLE_SESSION -DSQLITE_ENABLE_SNAPSHOT -DSQLITE_LIKE_DOESNT_MATCH_BLOBS -DSQLITE_OS_UNIX -DNDEBUG \
    -o libe_sqlite3.so sqlite3.c stubs.c -lm -lpthread
)
