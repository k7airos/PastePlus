#!/usr/bin/env swift

import Foundation

let rootURL = URL(fileURLWithPath: FileManager.default.currentDirectoryPath)
let appIconSwiftURL = rootURL.appendingPathComponent("Sources/PastePlus/AppIcon.swift")
let lucideDirURL = rootURL.appendingPathComponent("Sources/PastePlus/Resources/LucideIcons", isDirectory: true)
let outputURL = rootURL.appendingPathComponent("Sources/PastePlus/Resources/LucideIcons.dat")

let appIconSource = try String(contentsOf: appIconSwiftURL, encoding: .utf8)
guard let dictStart = appIconSource.range(of: "static let lucideNames: [String: String] = ["),
      let dictEnd = appIconSource.range(of: "\n    ]", range: dictStart.upperBound..<appIconSource.endIndex)
else {
    fputs("Failed to locate lucideNames in AppIcon.swift\n", stderr)
    exit(1)
}

let dictBody = String(appIconSource[dictStart.upperBound..<dictEnd.lowerBound])
var mappedNames = Set<String>()
for line in dictBody.split(separator: "\n") {
    guard let colon = line.range(of: ": \"") else { continue }
    let rest = line[colon.upperBound...]
    guard let endQuote = rest.firstIndex(of: "\"") else { continue }
    mappedNames.insert(String(rest[..<endQuote]))
}

let sortedNames = mappedNames.sorted()
guard !sortedNames.isEmpty else {
    fputs("No Lucide icon names parsed from AppIcon.swift\n", stderr)
    exit(1)
}

func extractPDFContentStream(_ pdfData: Data) -> Data? {
    guard let objRange = pdfData.range(of: Data("4 0 obj".utf8)),
          let streamStart = pdfData.range(of: Data("stream\n".utf8), in: objRange.upperBound..<pdfData.endIndex)
            ?? pdfData.range(of: Data("stream\r\n".utf8), in: objRange.upperBound..<pdfData.endIndex),
          let streamEnd = pdfData.range(of: Data("endstream".utf8), in: streamStart.upperBound..<pdfData.endIndex)
    else {
        return nil
    }
    var compressed = Data(pdfData[streamStart.upperBound..<streamEnd.lowerBound])
    if compressed.last == 0x0A { compressed.removeLast() }
    if compressed.last == 0x0D { compressed.removeLast() }
    guard compressed.count > 6 else { return nil }
    // Strip 2-byte zlib header + 4-byte Adler-32 trailer so NSData.decompressed(using: .zlib) can decode raw deflate.
    let rawDeflate = compressed.subdata(in: 2..<(compressed.count - 4))
    return try? (rawDeflate as NSData).decompressed(using: .zlib) as Data
}

var payload = Data()
var countLE = UInt16(sortedNames.count).littleEndian
withUnsafeBytes(of: &countLE) { payload.append(contentsOf: $0) }

for name in sortedNames {
    let pdfURL = lucideDirURL.appendingPathComponent("\(name).pdf")
    guard FileManager.default.fileExists(atPath: pdfURL.path) else {
        fputs("Missing mapped Lucide icon: \(name) (\(pdfURL.path))\n", stderr)
        exit(1)
    }
    let pdfData = try Data(contentsOf: pdfURL)
    guard let stream = extractPDFContentStream(pdfData),
          let nameData = name.data(using: .utf8),
          nameData.count <= Int(UInt8.max),
          stream.count <= Int(UInt16.max)
    else {
        fputs("Failed to extract PDF content stream: \(pdfURL.path)\n", stderr)
        exit(1)
    }
    payload.append(UInt8(nameData.count))
    payload.append(nameData)
    var streamLenLE = UInt16(stream.count).littleEndian
    withUnsafeBytes(of: &streamLenLE) { payload.append(contentsOf: $0) }
    payload.append(stream)
}

let compressedPack = try (payload as NSData).compressed(using: .zlib) as Data
if let existing = try? Data(contentsOf: outputURL), existing == compressedPack {
    print(outputURL.path)
    exit(0)
}
try compressedPack.write(to: outputURL, options: .atomic)
print(outputURL.path)
