import AVFoundation
import SafariServices
import SwiftUI
import UIKit
import WebKit

/// The game on the whole screen: `WindowGroup { MatGameView(options: ShellOptions(gameId: "vectorwings", title: "VectorWings")) }`.
/// No status bar, the home indicator hidden, the system gestures at the edges only on a second swipe (the touch controls sit there).
public struct MatGameView: View {
    private let options: ShellOptions

    public init(options: ShellOptions) {
        self.options = options
    }

    public var body: some View {
        GameWebView(options: options)
            .ignoresSafeArea()
            .background(Color(options.background).ignoresSafeArea())
            .statusBarHidden()
            .persistentSystemOverlays(.hidden)
            .defersSystemGestures(on: .all)
    }
}

struct GameWebView: UIViewControllerRepresentable {
    let options: ShellOptions

    func makeUIViewController(context: Context) -> GameViewController {
        GameViewController(options: options)
    }

    func updateUIViewController(_ controller: GameViewController, context: Context) {}
}

/// The WKWebView of the game (the counterpart of GameWindow on Windows): serves the web files at `matgame://<game>/<game>/`, speaks the bridge,
/// opens other addresses in Safari and reloads the page when WebKit's process ended in the background.
public final class GameViewController: UIViewController, WKNavigationDelegate, WKUIDelegate {
    private let options: ShellOptions
    private var webView: WKWebView!
    private var bridge: Bridge!
    private var resetting = false

    public init(options: ShellOptions) {
        self.options = options
        super.init(nibName: nil, bundle: nil)
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) { fatalError("init(coder:) is not used") }

    public override func viewDidLoad() {
        super.viewDidLoad()
        view.backgroundColor = options.background
        // the game's sound plays beside other apps' music and follows the silent switch
        try? AVAudioSession.sharedInstance().setCategory(.ambient, options: [.mixWithOthers])

        let configuration = WKWebViewConfiguration()
        configuration.setURLSchemeHandler(GameSchemeHandler(files: WebFiles(root: options.webRoot, gameId: options.gameId, startPage: options.startPage)),
                                          forURLScheme: GameScheme.name)
        configuration.allowsInlineMediaPlayback = true
        configuration.mediaTypesRequiringUserActionForPlayback = []
        configuration.websiteDataStore = .default()
        let content = configuration.userContentController
        let relay = MessageRelay()
        content.add(relay, name: "matgame")
        content.add(relay, name: "matgameLog")
        content.addUserScript(WKUserScript(source: Self.pageScript(origin: options.origin), injectionTime: .atDocumentStart, forMainFrameOnly: true))
        content.addUserScript(WKUserScript(source: Self.noZoomScript, injectionTime: .atDocumentEnd, forMainFrameOnly: true))

        webView = WKWebView(frame: view.bounds, configuration: configuration)
        webView.autoresizingMask = [.flexibleWidth, .flexibleHeight]
        webView.isOpaque = false
        webView.backgroundColor = options.background
        webView.scrollView.backgroundColor = options.background
        webView.scrollView.isScrollEnabled = false
        webView.scrollView.bounces = false
        webView.scrollView.contentInsetAdjustmentBehavior = .never
        webView.allowsLinkPreview = false
        // a game never zooms: fast taps on the touch controls are no double tap, two fingers on the screen no pinch
        webView.scrollView.minimumZoomScale = 1
        webView.scrollView.maximumZoomScale = 1
        webView.scrollView.bouncesZoom = false
        webView.allowsBackForwardNavigationGestures = false
        webView.navigationDelegate = self
        webView.uiDelegate = self
        #if DEBUG
        webView.isInspectable = true
        #endif
        view.addSubview(webView)

        let secrets = KeychainSecrets(gameId: options.gameId)
        #if DEBUG
        // the UI tests start like a fresh install: MATGAME_RESET=1 forgets the storage, the secrets and the page's data before the page loads
        if ProcessInfo.processInfo.environment["MATGAME_RESET"] == "1" {
            try? FileManager.default.removeItem(at: options.dataDirectory)
            secrets.removeAll()
            resetting = true
            WKWebsiteDataStore.default().removeData(ofTypes: WKWebsiteDataStore.allWebsiteDataTypes(), modifiedSince: .distantPast) { [weak self] in
                ShellLog.write("reset")
                self?.open()
            }
        }
        #endif
        let storage = ShellStorage(directory: options.dataDirectory, secrets: secrets)
        bridge = Bridge(options: options, storage: storage,
                        post: { [weak self] json in self?.webView.evaluateJavaScript(Bridge.script(for: json)) },
                        openBrowser: { [weak self] url in self?.present(url) })
        relay.receive = { [weak self] name, body in self?.received(name, body) }
        if !resetting { open() }
    }

    private func open() {
        ShellLog.write("open \(options.startURL.absoluteString) (\(options.version))")
        webView.load(URLRequest(url: options.startURL))
    }

    private func received(_ name: String, _ body: Any) {
        guard let text = body as? String else { return }
        if name == "matgameLog" {
            ShellLog.write("page: \(text)")
        } else {
            bridge.handle(text)
        }
    }

    /// The device sign-in and other pages of the master: Safari inside the app, the game keeps running behind it.
    private func present(_ url: URL) {
        let safari = SFSafariViewController(url: url)
        safari.dismissButtonStyle = .close
        (presentedViewController ?? self).present(safari, animated: true)
    }

    // MARK: navigation

    public func webView(_ webView: WKWebView, decidePolicyFor action: WKNavigationAction, decisionHandler: @escaping (WKNavigationActionPolicy) -> Void) {
        guard let url = action.request.url else { return decisionHandler(.cancel) }
        if url.scheme == GameScheme.name || url.scheme == "about" || url.scheme == "blob" || url.scheme == "data" {
            return decisionHandler(.allow)
        }
        if action.targetFrame?.isMainFrame == false {
            return decisionHandler(.allow)
        }
        decisionHandler(.cancel)
        openExternal(url)
    }

    /// target=_blank and window.open: in Safari.
    public func webView(_ webView: WKWebView, createWebViewWith configuration: WKWebViewConfiguration, for action: WKNavigationAction,
                        windowFeatures: WKWindowFeatures) -> WKWebView? {
        if let url = action.request.url { openExternal(url) }
        return nil
    }

    public func webViewWebContentProcessDidTerminate(_ webView: WKWebView) {
        ShellLog.write("web content process ended: reload")
        webView.load(URLRequest(url: options.startURL))
    }

    public func webView(_ webView: WKWebView, didFinish navigation: WKNavigation!) {
        webView.scrollView.pinchGestureRecognizer?.isEnabled = false
        webView.scrollView.setZoomScale(1, animated: false)
    }

    public func webView(_ webView: WKWebView, didFail navigation: WKNavigation!, withError error: Error) {
        ShellLog.write("navigation failed: \(error.localizedDescription)")
    }

    private func openExternal(_ url: URL) {
        guard ["http", "https", "mailto"].contains(url.scheme?.lowercased() ?? "") else { return }
        UIApplication.shared.open(url)
    }

    /// The page's viewport without zoom (WKWebView keeps to user-scalable=no) and no double-tap zoom anywhere (touch-action on the root).
    static let noZoomScript = """
    (() => {
        let meta = document.querySelector('meta[name=viewport]');
        if (!meta) { meta = document.createElement('meta'); meta.name = 'viewport'; document.head.appendChild(meta); }
        const keep = (meta.content || 'width=device-width, initial-scale=1').split(',').map(p => p.trim()).filter(p => p && !/^(maximum-scale|minimum-scale|user-scalable)=/.test(p));
        meta.content = [...keep, 'minimum-scale=1', 'maximum-scale=1', 'user-scalable=no'].join(', ');
        const style = document.createElement('style');
        style.textContent = 'html { touch-action: manipulation; -webkit-text-size-adjust: 100%; }';
        document.head.appendChild(style);
    })();
    """

    /// The bridge object of sdk/js/host.js (`window.MatGameBridge.postMessage(json)`) and, so the shell's log shows the page's errors,
    /// console.error, uncaught errors and rejected promises.
    static func pageScript(origin: String) -> String {
        """
        if (window === top && location.origin === '\(origin)') {
            window.MatGameBridge = { postMessage: text => window.webkit.messageHandlers.matgame.postMessage(String(text)) };
            (() => {
                const log = text => { try { window.webkit.messageHandlers.matgameLog.postMessage(String(text).slice(0, 4000)); } catch {} };
                const error = console.error.bind(console);
                console.error = (...args) => { log(args.map(a => a instanceof Error ? a.stack || a.message : typeof a === 'string' ? a : JSON.stringify(a)).join(' ')); error(...args); };
                window.addEventListener('error', e => log(`${e.message} (${e.filename}:${e.lineno})`));
                window.addEventListener('unhandledrejection', e => log(`unhandled: ${e.reason?.stack || e.reason}`));
                window.visualViewport?.addEventListener('resize', () => { if (Math.abs(visualViewport.scale - 1) > .01) log(`zoomed: ${visualViewport.scale.toFixed(2)}`); });
                window.addEventListener('load', () => log(`loaded: secure=${window.isSecureContext} gamepads=${'getGamepads' in navigator} webgl2=${!!document.createElement('canvas').getContext('webgl2')} ${innerWidth}x${innerHeight}@${devicePixelRatio}`));
            })();
        }
        """
    }
}

/// The script messages to the controller without the user content controller holding it (it would never be freed).
private final class MessageRelay: NSObject, WKScriptMessageHandler {
    var receive: ((String, Any) -> Void)?

    func userContentController(_ controller: WKUserContentController, didReceive message: WKScriptMessage) {
        receive?(message.name, message.body)
    }
}
