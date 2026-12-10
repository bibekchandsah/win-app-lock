#include "Config.h"
#include <fstream>
#include <sstream>
#include <unordered_map>
#include <variant>

namespace
{
    struct JsonValue;
    using JsonArray = std::vector<JsonValue>;
    using JsonObject = std::unordered_map<std::string, JsonValue>;

    struct JsonValue
    {
        enum Type { Null, Bool, Number, String, Array, Object };
        Type type = Null;
        bool b = false;
        double n = 0.0;
        std::string s;
        JsonArray arr;
        JsonObject obj;

        const JsonValue* Get(const char* key) const
        {
            if (type != Object) return nullptr;
            auto it = obj.find(key);
            return it == obj.end() ? nullptr : &it->second;
        }
        std::string AsString(const std::string& def = "") const
        {
            return type == String ? s : def;
        }
        double AsDouble(double def = 0.0) const
        {
            return type == Number ? n : def;
        }
        int AsInt(int def = 0) const
        {
            return type == Number ? (int)std::llround(n) : def;
        }
        bool AsBool(bool def = false) const
        {
            return type == Bool ? b : def;
        }
    };

    class JsonParser
    {
        const std::string& _src;
        size_t _pos = 0;
        int _depth = 0;

        void SkipWs()
        {
            while (_pos < _src.size())
            {
                char c = _src[_pos];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n') ++_pos;
                else break;
            }
        }

        bool ParseString(std::string& out)
        {
            if (_pos >= _src.size() || _src[_pos] != '"') return false;
            ++_pos;
            out.clear();
            while (_pos < _src.size())
            {
                char c = _src[_pos++];
                if (c == '"') return true;
                if (c == '\\')
                {
                    if (_pos >= _src.size()) return false;
                    char e = _src[_pos++];
                    switch (e)
                    {
                    case '"': out.push_back('"'); break;
                    case '\\': out.push_back('\\'); break;
                    case '/': out.push_back('/'); break;
                    case 'b': out.push_back('\b'); break;
                    case 'f': out.push_back('\f'); break;
                    case 'n': out.push_back('\n'); break;
                    case 'r': out.push_back('\r'); break;
                    case 't': out.push_back('\t'); break;
                    case 'u':
                    {
                        if (_pos + 4 > _src.size()) return false;
                        unsigned int cp = 0;
                        for (int i = 0; i < 4; ++i)
                        {
                            char h = _src[_pos++];
                            cp <<= 4;
                            if (h >= '0' && h <= '9') cp |= (unsigned int)(h - '0');
                            else if (h >= 'a' && h <= 'f') cp |= (unsigned int)(h - 'a' + 10);
                            else if (h >= 'A' && h <= 'F') cp |= (unsigned int)(h - 'A' + 10);
                            else return false;
                        }
                        if (cp < 0x80) out.push_back((char)cp);
                        else if (cp < 0x800)
                        {
                            out.push_back((char)(0xC0 | (cp >> 6)));
                            out.push_back((char)(0x80 | (cp & 0x3F)));
                        }
                        else
                        {
                            out.push_back((char)(0xE0 | (cp >> 12)));
                            out.push_back((char)(0x80 | ((cp >> 6) & 0x3F)));
                            out.push_back((char)(0x80 | (cp & 0x3F)));
                        }
                        break;
                    }
                    default: return false;
                    }
                }
                else
                {
                    out.push_back(c);
                }
                if (out.size() > 16384) return false;
            }
            return false;
        }

    public:
        explicit JsonParser(const std::string& src) : _src(src) {}

        bool Parse(JsonValue& out)
        {
            if (_depth > 16) return false;
            SkipWs();
            if (_pos >= _src.size()) return false;
            char c = _src[_pos];
            if (c == '{')
            {
                ++_depth;
                ++_pos;
                out = JsonValue{};
                out.type = JsonValue::Object;
                SkipWs();
                if (_pos < _src.size() && _src[_pos] == '}') { ++_pos; --_depth; return true; }
                while (_pos < _src.size())
                {
                    SkipWs();
                    std::string key;
                    if (!ParseString(key)) return false;
                    SkipWs();
                    if (_pos >= _src.size() || _src[_pos] != ':') return false;
                    ++_pos;
                    JsonValue val;
                    if (!Parse(val)) return false;
                    if (out.obj.size() < 128)
                        out.obj[std::move(key)] = std::move(val);
                    SkipWs();
                    if (_pos < _src.size() && _src[_pos] == ',') { ++_pos; continue; }
                    if (_pos < _src.size() && _src[_pos] == '}') { ++_pos; --_depth; return true; }
                    return false;
                }
                return false;
            }
            if (c == '[')
            {
                ++_depth;
                ++_pos;
                out = JsonValue{};
                out.type = JsonValue::Array;
                SkipWs();
                if (_pos < _src.size() && _src[_pos] == ']') { ++_pos; --_depth; return true; }
                while (_pos < _src.size())
                {
                    JsonValue val;
                    if (!Parse(val)) return false;
                    if (out.arr.size() < 64)
                        out.arr.push_back(std::move(val));
                    SkipWs();
                    if (_pos < _src.size() && _src[_pos] == ',') { ++_pos; continue; }
                    if (_pos < _src.size() && _src[_pos] == ']') { ++_pos; --_depth; return true; }
                    return false;
                }
                return false;
            }
            if (c == '"')
            {
                out = JsonValue{};
                out.type = JsonValue::String;
                return ParseString(out.s);
            }
            if (c == 't' && _src.compare(_pos, 4, "true") == 0)
            {
                _pos += 4; out = JsonValue{}; out.type = JsonValue::Bool; out.b = true; return true;
            }
            if (c == 'f' && _src.compare(_pos, 5, "false") == 0)
            {
                _pos += 5; out = JsonValue{}; out.type = JsonValue::Bool; out.b = false; return true;
            }
            if (c == 'n' && _src.compare(_pos, 4, "null") == 0)
            {
                _pos += 4; out = JsonValue{}; out.type = JsonValue::Null; return true;
            }
            if (c == '-' || (c >= '0' && c <= '9'))
            {
                size_t start = _pos;
                if (_src[_pos] == '-') ++_pos;
                while (_pos < _src.size() && ((_src[_pos] >= '0' && _src[_pos] <= '9') || _src[_pos] == '.' ||
                       _src[_pos] == 'e' || _src[_pos] == 'E' || _src[_pos] == '+' || _src[_pos] == '-'))
                {
                    ++_pos;
                }
                std::string numStr = _src.substr(start, _pos - start);
                try
                {
                    out = JsonValue{};
                    out.type = JsonValue::Number;
                    out.n = std::stod(numStr);
                    return std::isfinite(out.n);
                }
                catch (...) { return false; }
            }
            return false;
        }
    };

    bool IsSafeStoreFileName(const std::string& file)
    {
        if (file.empty() || file.size() > 80) return false;
        if (file.find("..") != std::string::npos) return false;
        if (file.find('/') != std::string::npos || file.find('\\') != std::string::npos) return false;
        size_t dot = file.rfind('.');
        if (dot == std::string::npos || dot == 0) return false;
        std::string id = file.substr(0, dot);
        std::string ext = file.substr(dot);
        if (!IsValidMediaId(id)) return false;
        return ext == ".png" || ext == ".mp4";
    }
}

std::wstring ResolveMediaPathInStore(const std::string& mediaFile)
{
    if (!IsSafeStoreFileName(mediaFile)) return L"";
    std::wstring path = GetStoreDirectory() + L"\\media\\" + Utf8ToWide(mediaFile);
    if (GetFileAttributesW(path.c_str()) == INVALID_FILE_ATTRIBUTES) return L"";
    return path;
}

bool LoadVirtualCamConfig(VirtualCamConfig& outConfig, uint64_t& lastWriteTick, const std::wstring& cameraDir)
{
    std::wstring baseDir = cameraDir.empty() ? GetStoreDirectory() : cameraDir;
    std::wstring configPath = baseDir + L"\\config.json";
    WIN32_FILE_ATTRIBUTE_DATA fad{};
    if (!GetFileAttributesExW(configPath.c_str(), GetFileExInfoStandard, &fad))
        return false;

    uint64_t writeTick = ((uint64_t)fad.ftLastWriteTime.dwHighDateTime << 32) | fad.ftLastWriteTime.dwLowDateTime;
    if (writeTick == lastWriteTick && lastWriteTick != 0)
        return false; // unchanged

    // Reject oversized configs (> 512 KB)
    uint64_t fileSize = ((uint64_t)fad.nFileSizeHigh << 32) | fad.nFileSizeLow;
    if (fileSize == 0 || fileSize > 512 * 1024)
        return false;

    HANDLE hFile = CreateFileW(configPath.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
        nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (hFile == INVALID_HANDLE_VALUE)
        return false;

    std::string raw((size_t)fileSize, '\0');
    DWORD bytesRead = 0;
    BOOL ok = ReadFile(hFile, raw.data(), (DWORD)fileSize, &bytesRead, nullptr);
    CloseHandle(hFile);
    if (!ok || bytesRead == 0)
        return false;
    raw.resize(bytesRead);

    JsonValue root;
    JsonParser parser(raw);
    if (!parser.Parse(root) || root.type != JsonValue::Object)
        return false;

    VirtualCamConfig cfg;
    cfg.version = writeTick;

    if (auto* v = root.Get("sourceMode"))
    {
        auto s = v->AsString("color");
        if (s == "camera") cfg.sourceMode = SourceMode::Camera;
        else if (s == "picture") cfg.sourceMode = SourceMode::Picture;
        else if (s == "video") cfg.sourceMode = SourceMode::Video;
        else cfg.sourceMode = SourceMode::Color;
    }
    if (auto* v = root.Get("activeMediaId"))
    {
        auto id = v->AsString();
        if (IsValidMediaId(id)) cfg.activeMediaId = id;
    }
    if (auto* v = root.Get("activeMediaFile"))
    {
        auto f = v->AsString();
        if (IsSafeStoreFileName(f)) cfg.activeMediaFile = f;
    }
    if (auto* v = root.Get("fallbackPictureId"))
    {
        auto id = v->AsString();
        if (IsValidMediaId(id)) cfg.fallbackPictureId = id;
    }
    if (auto* v = root.Get("fallbackPictureFile"))
    {
        auto f = v->AsString();
        if (IsSafeStoreFileName(f)) cfg.fallbackPictureFile = f;
    }
    if (auto* v = root.Get("colorHex")) cfg.colorArgb = ParseHexColor(v->AsString(), 0xFF1A1B26u);
    if (auto* v = root.Get("privacyBlurCamera")) cfg.privacyBlurCamera = v->AsBool(false);

    if (auto* v = root.Get("fitMode"))
    {
        auto s = v->AsString("fit");
        if (s == "fill") cfg.fitMode = FitMode::Fill;
        else if (s == "stretch") cfg.fitMode = FitMode::Stretch;
        else if (s == "center") cfg.fitMode = FitMode::Center;
        else cfg.fitMode = FitMode::Fit;
    }
    if (auto* v = root.Get("backgroundColorHex")) cfg.backgroundColorArgb = ParseHexColor(v->AsString(), 0xFF000000u);

    if (auto* v = root.Get("videoLoop")) cfg.videoLoop = v->AsBool(true);
    if (auto* v = root.Get("videoEndBehavior"))
    {
        auto s = v->AsString("hold");
        if (s == "camera") cfg.videoEndBehavior = VideoEndBehavior::SwitchToCamera;
        else if (s == "picture") cfg.videoEndBehavior = VideoEndBehavior::SwitchToPicture;
        else cfg.videoEndBehavior = VideoEndBehavior::HoldLastFrame;
    }
    if (auto* v = root.Get("startFromBeginning")) cfg.startFromBeginning = v->AsBool(true);
    if (auto* v = root.Get("videoPaused")) cfg.videoPaused = v->AsBool(false);
    if (auto* v = root.Get("videoRestartNonce")) cfg.videoRestartNonce = (uint64_t)std::max(0, v->AsInt(0));
    if (auto* v = root.Get("videoSeekSeconds")) cfg.videoSeekSeconds = std::max(0.0, v->AsDouble(0.0));
    if (auto* v = root.Get("videoSeekNonce")) cfg.videoSeekNonce = (uint64_t)std::max(0, v->AsInt(0));
    if (auto* v = root.Get("playbackSpeed")) cfg.playbackSpeed = std::clamp((float)v->AsDouble(1.0), 0.5f, 2.0f);

    if (auto* v = root.Get("crossfadeEnabled")) cfg.crossfadeEnabled = v->AsBool(true);
    if (auto* v = root.Get("transitionMs")) cfg.transitionMs = std::clamp(v->AsInt(300), 0, 500);

    if (auto* v = root.Get("outputWidth")) cfg.outputWidth = (uint32_t)std::clamp(v->AsInt(1280), 320, 1920);
    if (auto* v = root.Get("outputHeight")) cfg.outputHeight = (uint32_t)std::clamp(v->AsInt(720), 240, 1080);
    if (auto* v = root.Get("outputFps")) cfg.outputFps = (uint32_t)std::clamp(v->AsInt(30), 15, 60);

    if (auto* v = root.Get("mirrorWatermarksWithVideo")) cfg.mirrorWatermarksWithVideo = v->AsBool(false);
    if (auto* v = root.Get("physicalCameraDeviceId")) cfg.physicalCameraDeviceId = Utf8ToWide(v->AsString());
    if (auto* v = root.Get("flipH")) cfg.flipH = v->AsBool(false);
    if (auto* v = root.Get("flipV")) cfg.flipV = v->AsBool(false);
    if (auto* v = root.Get("rotateDeg"))
    {
        int r = v->AsInt(0);
        if (r == 90 || r == 180 || r == 270) cfg.rotateDeg = r;
    }
    if (auto* v = root.Get("zoom")) cfg.zoom = std::clamp((float)v->AsDouble(1.0), 1.0f, 4.0f);
    if (auto* v = root.Get("panX")) cfg.panX = std::clamp((float)v->AsDouble(0.0), -1.0f, 1.0f);
    if (auto* v = root.Get("panY")) cfg.panY = std::clamp((float)v->AsDouble(0.0), -1.0f, 1.0f);
    if (auto* v = root.Get("brightness")) cfg.brightness = std::clamp((float)v->AsDouble(0.0), -1.0f, 1.0f);
    if (auto* v = root.Get("contrast")) cfg.contrast = std::clamp((float)v->AsDouble(0.0), -1.0f, 1.0f);
    if (auto* v = root.Get("saturation")) cfg.saturation = std::clamp((float)v->AsDouble(0.0), -1.0f, 1.0f);

    if (auto* v = root.Get("fallbackOnMissing"))
        cfg.fallbackOnMissing = (v->AsString("color") == "camera") ? FallbackOnMissing::Camera : FallbackOnMissing::Color;

    if (auto* arr = root.Get("layers"); arr && arr->type == JsonValue::Array)
    {
        size_t count = std::min<size_t>(arr->arr.size(), 10);
        for (size_t i = 0; i < count; ++i)
        {
            const auto& item = arr->arr[i];
            if (item.type != JsonValue::Object) continue;
            WatermarkLayerConfig l;
            if (auto* p = item.Get("id")) l.id = p->AsString();
            if (auto* p = item.Get("name")) l.name = p->AsString();
            if (auto* p = item.Get("type"))
            {
                auto ts = p->AsString("text");
                if (ts == "image") l.type = LayerType::Image;
                else if (ts == "datetime") l.type = LayerType::DateTime;
                else if (ts == "camera") l.type = LayerType::Camera;
                else l.type = LayerType::Text;
            }
            if (auto* p = item.Get("visible")) l.visible = p->AsBool(true);
            if (auto* p = item.Get("zOrder")) l.zOrder = p->AsInt((int)i);
            if (auto* p = item.Get("anchor")) l.anchor = std::clamp(p->AsInt(6), 0, 8);
            if (auto* p = item.Get("xPercent")) l.xPercent = std::clamp((float)p->AsDouble(5.0), -100.0f, 100.0f);
            if (auto* p = item.Get("yPercent")) l.yPercent = std::clamp((float)p->AsDouble(5.0), -100.0f, 100.0f);
            if (auto* p = item.Get("scalePercent")) l.scalePercent = std::clamp((float)p->AsDouble(10.0), 1.0f, 100.0f);
            if (auto* p = item.Get("rotationDeg")) l.rotationDeg = std::clamp((float)p->AsDouble(0.0), -180.0f, 180.0f);
            if (auto* p = item.Get("opacity")) l.opacity = std::clamp((float)p->AsDouble(1.0), 0.0f, 1.0f);

            if (auto* p = item.Get("applyCamera")) l.applyCamera = p->AsBool(true);
            if (auto* p = item.Get("applyPicture")) l.applyPicture = p->AsBool(true);
            if (auto* p = item.Get("applyVideo")) l.applyVideo = p->AsBool(true);
            if (auto* p = item.Get("applyColor")) l.applyColor = p->AsBool(true);

            if (auto* p = item.Get("text")) l.text = Utf8ToWide(p->AsString());
            if (auto* p = item.Get("fontFamily"))
            {
                auto ff = Utf8ToWide(p->AsString("Segoe UI"));
                if (!ff.empty()) l.fontFamily = ff;
            }
            if (auto* p = item.Get("fontSize")) l.fontSize = std::clamp((float)p->AsDouble(28.0), 6.0f, 240.0f);
            if (auto* p = item.Get("bold")) l.bold = p->AsBool(false);
            if (auto* p = item.Get("italic")) l.italic = p->AsBool(false);
            if (auto* p = item.Get("colorHex")) l.colorArgb = ParseHexColor(p->AsString(), 0xFFFFFFFFu);
            if (auto* p = item.Get("outlineColorHex")) l.outlineColorArgb = ParseHexColor(p->AsString(), 0xFF000000u);
            if (auto* p = item.Get("outlineWidth")) l.outlineWidth = std::clamp((float)p->AsDouble(0.0), 0.0f, 16.0f);
            if (auto* p = item.Get("shadowEnabled")) l.shadowEnabled = p->AsBool(true);
            if (auto* p = item.Get("pillEnabled")) l.pillEnabled = p->AsBool(false);
            if (auto* p = item.Get("pillColorHex")) l.pillColorArgb = ParseHexColor(p->AsString(), 0xAA000000u);
            if (auto* p = item.Get("pillOpacity")) l.pillOpacity = std::clamp((float)p->AsDouble(0.65), 0.0f, 1.0f);
            if (auto* p = item.Get("pillPadding")) l.pillPadding = std::clamp((float)p->AsDouble(8.0), 0.0f, 48.0f);
            if (auto* p = item.Get("pillCornerRadius")) l.pillCornerRadius = std::clamp((float)p->AsDouble(6.0), 0.0f, 300.0f);
            if (auto* p = item.Get("alignment")) l.alignment = std::clamp(p->AsInt(0), 0, 2);
            if (auto* p = item.Get("dateTimeFormat")) l.dateTimeFormat = Utf8ToWide(p->AsString("HH:mm:ss"));
            if (auto* p = item.Get("use24Hour")) l.use24Hour = p->AsBool(true);

            if (auto* p = item.Get("mediaFile"))
            {
                auto f = p->AsString();
                if (IsSafeStoreFileName(f)) l.mediaId = f;
            }
            if (auto* p = item.Get("imageFlipH")) l.imageFlipH = p->AsBool(false);

            cfg.layers.push_back(std::move(l));
        }

        std::sort(cfg.layers.begin(), cfg.layers.end(),
            [](const WatermarkLayerConfig& a, const WatermarkLayerConfig& b) { return a.zOrder < b.zOrder; });
    }

    lastWriteTick = writeTick;
    outConfig = std::move(cfg);
    return true;
}

void WriteRuntimeStatus(bool active, const std::string& sourceMode, const std::string& mediaName, double videoPosSeconds, const std::wstring& cameraDir)
{
    try
    {
        std::wstring dir = cameraDir.empty() ? GetStoreDirectory() : cameraDir;
        if (!cameraDir.empty())
        {
            std::wstring camerasRoot = GetStoreDirectory() + L"\\cameras";
            CreateDirectoryW(camerasRoot.c_str(), nullptr);
            CreateDirectoryW(dir.c_str(), nullptr);
        }
        std::wstring tmpPath = dir + L"\\status.json.tmp";
        std::wstring dstPath = dir + L"\\status.json";
        std::ostringstream ss;
        ss << "{\"active\":" << (active ? "true" : "false")
           << ",\"sourceMode\":\"" << sourceMode << "\""
           << ",\"mediaName\":\"";
        for (char c : mediaName)
        {
            if (c == '"' || c == '\\') ss << '\\' << c;
            else if ((unsigned char)c >= 0x20) ss << c;
        }
        ss << "\",\"videoPositionSeconds\":" << videoPosSeconds
           << ",\"pid\":" << GetCurrentProcessId() << "}";
        std::string payload = ss.str();

        HANDLE h = CreateFileW(tmpPath.c_str(), GENERIC_WRITE, FILE_SHARE_READ, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (h != INVALID_HANDLE_VALUE)
        {
            DWORD written = 0;
            WriteFile(h, payload.data(), (DWORD)payload.size(), &written, nullptr);
            CloseHandle(h);
            MoveFileExW(tmpPath.c_str(), dstPath.c_str(), MOVEFILE_REPLACE_EXISTING);
        }
    }
    catch (...) {}
}
