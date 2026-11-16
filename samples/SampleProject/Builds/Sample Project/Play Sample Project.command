#!/bin/bash
cd "$(dirname "$0")"
if ! command -v dotnet >/dev/null 2>&1; then
  echo "This game needs the .NET 10 runtime: https://dotnet.microsoft.com/download"
  read -n 1 -s -r -p "Press any key to close."
  exit 1
fi
exec dotnet "Engine/Geewiz.Editor.dll" --player "Game"
