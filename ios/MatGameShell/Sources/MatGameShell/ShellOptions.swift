import Foundation
import UIKit

/// Optional StoreKit adapter supplied by the app. Product IDs and delivery stay with that game.
public protocol GameStore: AnyObject {
    var onChange: (() -> Void)? { get set }
    /// The page shows the `localizedDescription` of an error: it is a sentence for the player, never one of StoreKit or GameKit.
    @MainActor func call(_ method: String, arguments: [String]) async throws -> Any
}

/// What a game app tells the shell (the counterpart of ShellOptions in MatGame.Shell).
public struct ShellOptions {
    /// The game id (`vectorwings`): the path of its web files (`/<game>/`) and the name of its storage.
    public var gameId: String
    /// The name of the game: "Kasse 13 · iPad" is what the master calls this app where the player confirms the sign-in and in the list of devices.
    public var title: String
    /// "iPhone" or "iPad".
    public var device: String
    /// The master the app plays against at first start (`https://games.matcloud.info`); nil = offline until the player adds one.
    public var defaultServer: String?
    /// True: the app plays only against `defaultServer` (Info.plist `MatGameFixedServer`): the game shows no server choice and signs in by itself.
    public var fixedServer: Bool
    /// The folder that contains `<game>/` with the web files (the app's `Web` folder).
    public var webRoot: URL
    /// The page of the game below `/<game>/`.
    public var startPage: String
    /// The colour behind the page while it loads.
    public var background: UIColor
    /// The version the master sees (`0.3.0-20261215.1302`; `local-…` in debug builds, never held back by a minimum client).
    public var version: String
    /// `release` or `local`.
    public var channel: String
    /// Where storage.json lives (Application Support/MatGame/<game>).
    public var dataDirectory: URL
    /// Omit this for games without a shop. No payment API is exposed in that case.
    public var store: GameStore?

    /// The options of a game app: the default server and whether it is fixed from Info.plist (`MatGameDefaultServer`, `MatGameFixedServer`) unless given,
    /// the web files from the bundle's `Web` folder.
    public init(gameId: String, title: String, defaultServer: String? = nil, fixedServer: Bool? = nil, background: UIColor = .black, startPage: String = "index.html",
                bundle: Bundle = .main) {
        self.gameId = gameId
        self.title = title
        self.device = UIDevice.current.userInterfaceIdiom == .pad ? "iPad" : "iPhone"
        var configured = defaultServer ?? (bundle.object(forInfoDictionaryKey: "MatGameDefaultServer") as? String)
        #if DEBUG
        // the UI tests choose the master (MATGAME_SERVER=https://offline.invalid plays offline)
        if let server = ProcessInfo.processInfo.environment["MATGAME_SERVER"], !server.isEmpty { configured = server }
        #endif
        self.defaultServer = configured?.isEmpty == false ? configured : nil
        self.fixedServer = fixedServer ?? (bundle.object(forInfoDictionaryKey: "MatGameFixedServer") as? Bool ?? false)
        self.webRoot = bundle.resourceURL!.appendingPathComponent("Web", isDirectory: true)
        self.startPage = startPage
        self.background = background
        let short = bundle.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0.0.0"
        let build = bundle.object(forInfoDictionaryKey: "CFBundleVersion") as? String ?? "0"
        #if DEBUG
        self.version = "local-\(build)"
        self.channel = "local"
        #else
        self.version = "\(short)-\(build)"
        self.channel = "release"
        #endif
        let support = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first!
        self.dataDirectory = support.appendingPathComponent("MatGame", isDirectory: true).appendingPathComponent(gameId, isDirectory: true)
    }

    /// The page the shell opens: `matgame://<game>/<game>/` (debug builds: `MATGAME_QUERY=preview=1&mission=0` adds a query, as for the previews in the browser).
    public var startURL: URL {
        var text = "\(GameScheme.name)://\(gameId)/\(gameId)/"
        #if DEBUG
        if let query = ProcessInfo.processInfo.environment["MATGAME_QUERY"], !query.isEmpty { text += "?" + query }
        #endif
        return URL(string: text)!
    }

    /// The origin of the page (`matgame://<game>`).
    public var origin: String {
        "\(GameScheme.name)://\(gameId)"
    }
}
