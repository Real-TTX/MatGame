import Foundation
import os

/// The shell's log: the unified log (subsystem MatGameShell) and, in debug builds, the console of `simctl launch --console-pty`.
public enum ShellLog {
    private static let logger = Logger(subsystem: "MatGameShell", category: "shell")

    public static func write(_ message: String) {
        logger.notice("\(message, privacy: .public)")
        #if DEBUG
        print("[MatGameShell] \(message)")
        #endif
    }
}
