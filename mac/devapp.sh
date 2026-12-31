#!/bin/bash
# Quick unoptimised app for work on the window: build/x/Dev.app
cd "$(dirname "$0")/.." && mkdir -p build/x/Dev.app/Contents/{MacOS,Resources} && swiftc -swift-version 5 -Onone -module-name G80MapTrimmer -target "$(uname -m)-apple-macos11.0" mac/Core/{Base,Region,RoadMap,Search,Card,Work,Model,Drives,HTTP,Updater}.swift mac/App/*.swift -o build/x/Dev.app/Contents/MacOS/Dev && cp shared/*.json build/x/Dev.app/Contents/Resources/
