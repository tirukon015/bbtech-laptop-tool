import CryptoKit
import Foundation

/// A question from the website: bbtechdiag://scan?v=1&n=<nonce>&k=<key>&o=<origin>&m=<identify|diagnose>&b=<browser>
/// This is all the agent accepts from outside. It names a fixed action; there is no command, path or address to run.
public struct ScanRequest: Equatable {
    public enum Mode: String { case identify, diagnose }
    public enum Failure: Error, Equatable { case notARequest, unknownWebsite(String) }
    public let nonce: String, key: Data, origin: String, mode: Mode, browser: String

    public init(url: URL, allowedOrigins: [String]) throws {
        guard url.scheme?.lowercased() == "bbtechdiag", url.host == "scan", let items = URLComponents(url: url, resolvingAgainstBaseURL: false)?.queryItems else { throw Failure.notARequest }
        func q(_ n: String) -> String { let found = items.filter { $0.name == n }; return found.count == 1 ? found[0].value ?? "" : "" }
        let safe = CharacterSet(charactersIn: "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_")
        nonce = q("n")
        guard q("v") == "1", (16...64).contains(nonce.count), nonce.unicodeScalars.allSatisfy(safe.contains), let k = Data(base64url: q("k")), k.count == 32, let m = Mode(rawValue: q("m")) else { throw Failure.notARequest }
        key = k; mode = m; browser = q("b"); origin = q("o")
        // Exact comparison: the report only ever goes to a website built into this app.
        guard allowedOrigins.contains(origin) else { throw Failure.unknownWebsite(origin) }
    }

    /// The page that receives the report. It is after "#", which browsers never send to a server.
    public func answer(_ report: Data) -> URL? {
        let d = report.base64url
        let mac = Data(HMAC<SHA256>.authenticationCode(for: Data("\(nonce).\(d)".utf8), using: SymmetricKey(data: key)))
        return URL(string: "\(origin)/agent#v=1&n=\(nonce)&s=\(mac.base64url)&d=\(d)")
    }
    /// The report must open in the browser that asked, because only that one knows the question.
    public var browserBundleId: String? { ["safari": "com.apple.Safari", "chrome": "com.google.Chrome", "firefox": "org.mozilla.firefox", "edge": "com.microsoft.edgemac"][browser] }
}

public extension Data {
    var base64url: String { base64EncodedString().replacingOccurrences(of: "+", with: "-").replacingOccurrences(of: "/", with: "_").replacingOccurrences(of: "=", with: "") }
    init?(base64url s: String) {
        let t = s.replacingOccurrences(of: "-", with: "+").replacingOccurrences(of: "_", with: "/")
        self.init(base64Encoded: t + String(repeating: "=", count: (4 - t.count % 4) % 4))
    }
}
