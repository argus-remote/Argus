import SwiftUI

struct ContentView: View {
    @State private var server: String = UserDefaults.standard.string(forKey: "server") ?? ""
    @State private var input: String = UserDefaults.standard.string(forKey: "server") ?? ""
    @State private var canGoBack = false

    var body: some View {
        Group {
            if let url = URL(string: server), !server.isEmpty {
                WebView(serverURL: url, onFailure: { server = "" }, canGoBack: $canGoBack)
                    .ignoresSafeArea()
                    .preferredColorScheme(.dark)
            } else {
                setup
            }
        }
    }

    private var setup: some View {
        VStack(alignment: .leading, spacing: 16) {
            Text("Argus")
                .font(.largeTitle.bold())
            Text("Connect to your Argus server")
                .foregroundStyle(.secondary)
            TextField("https://host:port", text: $input)
                .textInputAutocapitalization(.never)
                .autocorrectionDisabled()
                .keyboardType(.URL)
                .textFieldStyle(.roundedBorder)
            Button("Open dashboard") {
                let normalized = normalize(input)
                guard !normalized.isEmpty else { return }
                UserDefaults.standard.set(normalized, forKey: "server")
                server = normalized
            }
            .buttonStyle(.borderedProminent)
            Text("Use https:// - a self-signed certificate is accepted only after an explicit confirmation.")
                .font(.footnote)
                .foregroundStyle(.secondary)
            Spacer()
        }
        .padding(24)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(Color(red: 0.043, green: 0.071, blue: 0.125).ignoresSafeArea())
        .preferredColorScheme(.dark)
    }

    private func normalize(_ value: String) -> String {
        var text = value.trimmingCharacters(in: .whitespacesAndNewlines)
        if text.isEmpty { return "" }
        let lower = text.lowercased()
        if !lower.hasPrefix("http://") && !lower.hasPrefix("https://") {
            text = "https://" + text
        }
        while text.hasSuffix("/") { text.removeLast() }
        guard let url = URL(string: text), let scheme = url.scheme, let host = url.host, !host.isEmpty else {
            return ""
        }
        let formattedHost = host.contains(":") ? "[\(host)]" : host
        if let port = url.port {
            return "\(scheme)://\(formattedHost):\(port)"
        }
        return "\(scheme)://\(formattedHost)"
    }
}
