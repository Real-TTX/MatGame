import SafariServices
import SwiftUI

/// The page of the master where the player confirms the sign-in, with its code above it: the page asks whether the game shows the same one, and behind the page
/// nobody could see it (as MatSignInPage of MatKit does in the other apps).
struct SignInPage: View {
    let safari: SFSafariViewController
    let code: String
    /// The colour of the game: a white bar above a dark game would look like part of another app.
    let background: UIColor

    var body: some View {
        VStack(spacing: 0) {
            HStack(alignment: .firstTextBaseline, spacing: 10) {
                Text(verbatim: "Dein Code")
                    .font(.subheadline)
                    .foregroundStyle(.secondary)
                Text(verbatim: code)
                    .font(.system(.title3, design: .monospaced).weight(.semibold))
                    .speechSpellsOutCharacters()
            }
            .lineLimit(1)
            .minimumScaleFactor(0.6)
            .padding(.horizontal, 16)
            .padding(.vertical, 12)
            .frame(maxWidth: .infinity)
            .accessibilityElement(children: .combine)
            .accessibilityIdentifier("pageCode")
            .environment(\.colorScheme, background.isDark ? .dark : .light)
            SafariPage(controller: safari)
                .ignoresSafeArea(edges: [.horizontal, .bottom])
        }
        .background(Color(uiColor: background))
    }

    /// The code in the address of the master's sign-in page (`/link?code=ABCD-EFGH`, docs/PROTOCOL.md "Addresses of a master"); nil for every other page.
    static func code(in url: URL) -> String? {
        guard url.lastPathComponent == "link" else { return nil }
        let items = URLComponents(url: url, resolvingAgainstBaseURL: false)?.queryItems
        guard let code = items?.first(where: { $0.name == "code" })?.value, !code.isEmpty else { return nil }
        return code
    }
}

extension UIColor {
    /// Whether light text is the readable one on it.
    var isDark: Bool {
        var red: CGFloat = 0
        var green: CGFloat = 0
        var blue: CGFloat = 0
        getRed(&red, green: &green, blue: &blue, alpha: nil)
        return 0.299 * red + 0.587 * green + 0.114 * blue < 0.5
    }
}

private struct SafariPage: UIViewControllerRepresentable {
    let controller: SFSafariViewController

    func makeUIViewController(context: Context) -> SFSafariViewController { controller }

    func updateUIViewController(_ controller: SFSafariViewController, context: Context) {}
}
