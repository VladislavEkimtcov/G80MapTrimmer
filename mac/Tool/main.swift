// Command line for tests and agents (not released):  g80trim <command> ...   see Core/Cli.swift
import Foundation
setvbuf(stdout, nil, _IOLBF, 0)
exit(Cli.run(Array(CommandLine.arguments.dropFirst())))
