#!/bin/bash
# Quick build of the command line only, for work on the core.
cd "$(dirname "$0")/.." && mkdir -p build && swiftc -swift-version 5 -O -wmo mac/Core/{Base,Region,RoadMap,Search,Card,Work,Cli}.swift mac/Tool/main.swift -o build/g80trim
