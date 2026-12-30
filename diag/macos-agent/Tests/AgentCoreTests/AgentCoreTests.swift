import XCTest
@testable import AgentCore

final class AgentCoreTests: XCTestCase {
    let site = ["https://diag.bbtech.com.my"]
    let key = String(repeating: "A", count: 43)
    func url(_ change: [String: String] = [:]) -> URL {
        var q = ["v": "1", "n": "AAAAAAAAAAAAAAAAAAAAAA", "k": key, "o": "https://diag.bbtech.com.my", "m": "diagnose", "b": "safari"]; q.merge(change) { $1 }
        var c = URLComponents(); c.scheme = "bbtechdiag"; c.host = "scan"; c.queryItems = q.map { URLQueryItem(name: $0.key, value: $0.value) }; return c.url!
    }
    func testAcceptsAScan() throws {
        let r = try ScanRequest(url: url(), allowedOrigins: site)
        XCTAssertEqual(r.mode, .diagnose); XCTAssertEqual(r.browserBundleId, "com.apple.Safari")
    }
    func testRefusesOtherWebsites() {
        for o in ["https://evil.test", "http://diag.bbtech.com.my", "https://diag.bbtech.com.my.evil.test", "https://diag.bbtech.com.my/", "https://diag.bbtech.com.my@evil.test", ""] {
            XCTAssertThrowsError(try ScanRequest(url: url(["o": o]), allowedOrigins: site)) { XCTAssertEqual($0 as? ScanRequest.Failure, .unknownWebsite(o)) }
        }
    }
    func testRefusesAnythingThatIsNotAScan() {
        for c in [["v": "2"], ["n": "short"], ["n": "AAAAAAAAAAAAAAAAAAAA&d=x"], ["k": "AAAA"], ["m": "run"]] { XCTAssertThrowsError(try ScanRequest(url: url(c), allowedOrigins: site)) }
        for s in ["bbtechdiag://run?v=1", "bbtechdiag:scan", "https://diag.bbtech.com.my/scan"] { XCTAssertThrowsError(try ScanRequest(url: URL(string: s)!, allowedOrigins: site)) }
        XCTAssertThrowsError(try ScanRequest(url: URL(string: url().absoluteString + "&o=https://evil.test")!, allowedOrigins: site))
    }
    /// The same example is in diag/web/tests/unit/handover-vector.test.ts: both sides must agree on it.
    func testAnswerIsTheOneTheWebsiteExpects() throws {
        let a = try XCTUnwrap(ScanRequest(url: url(), allowedOrigins: site).answer(Data("{\"a\":\"ü?>\"}".utf8)))
        XCTAssertEqual(a.absoluteString, "https://diag.bbtech.com.my/agent#v=1&n=AAAAAAAAAAAAAAAAAAAAAA&s=L73MfcBR9v_OHeDxEfBHA1DoZiLVWkXz30E_bSvf0MU&d=eyJhIjoiw7w_PiJ9")
    }
    func testReportUsesTheAgreedNames() throws {
        var r = Report(arch: "arm64", translated: false); r.system.systemUuid = "U"; r.battery = .init(present: true); r.battery?.fullChargeCapacityMah = 4433
        var d = Report.Drive(); d.rawHealth = ["percentage_used": "3"]; r.storage = [d]
        r.diagnostics = [.init(id: "Cpu", result: "PASS", started: Date(), detail: "", measurements: ["threads": 8, "note": "x"])]
        let j = try XCTUnwrap(JSONSerialization.jsonObject(with: r.json()) as? [String: Any])
        XCTAssertEqual((j["system"] as? [String: Any])?["system_uuid"] as? String, "U"); XCTAssertEqual((j["battery"] as? [String: Any])?["full_charge_capacity_mah"] as? Int, 4433)
        XCTAssertEqual(((j["storage"] as? [[String: Any]])?[0]["raw_health"] as? [String: String])?["percentage_used"], "3")
        XCTAssertEqual(((j["diagnostics"] as? [[String: Any]])?[0]["measurements"] as? [String: Any])?["threads"] as? Int, 8)
        XCTAssertNil((j["system"] as? [String: Any])?["serial_number"])
    }
    func testNvmeLog() {
        var b = [UInt8](repeating: 0, count: 512); XCTAssertNil(Parse.nvme(b))
        b[1] = 0x30; b[2] = 0x01; b[3] = 100; b[5] = 3; b[128] = 0x2C; b[129] = 0x03; b[160] = 2
        let r = Parse.nvme(b)!; XCTAssertEqual(r["composite_temperature_k"], "304"); XCTAssertEqual(r["percentage_used"], "3"); XCTAssertEqual(r["power_on_hours"], "812"); XCTAssertEqual(r["media_and_data_integrity_errors"], "2")
    }
    func testAtaAttributes() {
        var b = [UInt8](repeating: 0, count: 512)
        for (n, (id, raw)) in [(5, 7), (194, 0x2A0011_0023), (197, 1), (9, 5000)].enumerated() { let at = 2 + n * 12; b[at] = UInt8(id); for i in 0..<6 { b[at + 5 + i] = UInt8((raw >> (8 * i)) & 0xFF) } }
        XCTAssertEqual(Parse.ata(b), ["reallocated_sector_count": "7", "temperature_c": "35", "current_pending_sector_count": "1", "power_on_hours": "5000"])
        XCTAssertNil(Parse.ata([UInt8](repeating: 0, count: 512)))
    }
    func testNames() {
        XCTAssertEqual(Parse.modelName("MacBook Pro (13-inch, M1, 2020)"), "MacBook Pro"); XCTAssertNil(Parse.modelName(nil))
        XCTAssertEqual(["MacBook Air", "iMac Pro", "Mac mini", "Mac Studio", "Mac Pro", "MacBookPro17,1", "Mac14,2"].map(Parse.chassis), ["laptop", "all_in_one", "desktop", "desktop", "desktop", "laptop", "unknown"])
        XCTAssertEqual(Parse.bytes("16 GB"), 17_179_869_184); XCTAssertNil(Parse.bytes("empty")); XCTAssertNil(Parse.known("Unknown")); XCTAssertEqual(Parse.known("LPDDR5"), "LPDDR5"); XCTAssertEqual(Parse.leadingInt("2133 MHz"), 2133)
    }
}
