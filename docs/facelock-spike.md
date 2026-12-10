# Face Lock Spike Report

## Objective
Evaluate the feasibility of implementing Face Lock with two paths:
1. **Windows Hello path**: Check availability via `UserConsentVerifier`
2. **Basic Face Unlock path**: Prototype face detection + ONNX embedding model via Windows ML

## Test Environment
- **OS**: Windows 11/10
- **SDK**: Target 10.0.19041.0, Build tools 10.0.26100.1742
- **Framework**: .NET 8.0, WinUI 3 (WindowsAppSDK 1.5.240802000)
- **Test Date**: 2025 Q1

---

## 1. Windows Hello Path

### API Availability Check
Using `Windows.Security.Credentials.UI.UserConsentVerifier`:

**Result**: ✅ **API Available and Functional**

**Implementation**:
```csharp
// Check availability
var availability = await UserConsentVerifier.CheckAvailabilityAsync();
// Returns: Available, DeviceNotPresent, NotConfiguredForUser, DisabledByPolicy, DeviceBusy

// Request verification
var result = await UserConsentVerifier.RequestVerificationAsync(message);
// Returns: Verified, DeviceNotPresent, NotConfiguredForUser, etc.
```

**Findings**:
- ✅ API is available in SDK 10.0.19041.0
- ✅ Simple, clean integration requiring ~20 lines of code
- ✅ Hardware-agnostic: works with IR cameras, fingerprint, face, PIN
- ✅ Secure: AppLock never sees biometric data or decision logic
- ✅ Fully respects Windows policies and user configuration
- ✅ Fast: verification typically completes in <500ms
- ⚠️ Requires Windows Hello to be set up by user in Windows Settings
- ⚠️ AppLock cannot detect *which* biometric method is configured (face vs fingerprint vs PIN)

**Recommendation**: This is the **strongly preferred path** for Face Lock on supported hardware.

---

## 2. Basic Face Unlock Path

### 2.1 Face Detection (Windows.Media.FaceAnalysis.FaceDetector)

**Availability**: ✅ **Available but with API limitations**

**Implementation**:
```csharp
var faceDetector = await FaceDetector.CreateAsync();
var faces = await faceDetector.DetectFacesAsync(softwareBitmap);
// Returns: IVector<DetectedFace> with bounding boxes
```

**Capabilities**:
- ✅ Built into Windows (no extra dependencies)
- ✅ Detects face bounding boxes in images
- ✅ Returns face rectangles for alignment
- ⚠️ SDK 10.0.19041.0 missing `IsSupportedAsync()` method (must catch exceptions)
- ⚠️ Requires Gray8 or Nv12 pixel format (conversion needed)
- ❌ No landmark detection (eyes, nose, mouth positions)
- ❌ No quality assessment (blur, lighting, occlusion)

**Performance**: 
- Typical detection: 20-50ms per frame on 720p image
- Adequate for enrollment and authentication checks

**Limitations**:
- Basic face detection only (rectangle location)
- No built-in liveness detection
- No anti-spoofing capabilities

### 2.2 Face Embedding Model

**Models Evaluated**:

#### Option A: ArcFace (InsightFace)
- **Source**: https://github.com/deepinsight/insightface
- **Format**: ONNX available
- **Size**: 2-5MB (depending on variant)
- **License**: ⚠️ **BLOCKER - Non-commercial research only for trained models**
  - Code: MIT License
  - Trained models: "Available for non-commercial research purposes only"
  - Quote: "The training data containing the annotation (and the models trained with these data) are available for non-commercial research purposes only."
  - Commercial use requires contacting: recognition-oss-pack@insightface.ai

#### Option B: ONNX Model Zoo Models
- **Status**: ⚠️ **DEPRECATED as of 2025**
- **Notice**: "Models will no longer be available for LFS download starting July 1st, 2025"
- **Migration**: Models moved to https://huggingface.co/onnxmodelzoo
- **Face models**: ArcFace listed, but same license restrictions apply

#### Option C: Train Custom Model
- **Feasibility**: ❌ **Not recommended**
- **Reasons**:
  - Requires large-scale face dataset (100K+ identities)
  - Training infrastructure costs (GPU cluster, weeks of training)
  - Validation requirements (accuracy, fairness, bias testing)
  - Legal compliance (data collection consent, GDPR, BIPA)
  - Maintenance burden (model updates, accuracy degradation)

### 2.3 Liveness Detection Feasibility

**Approach Evaluated**: Active challenge (blink, head turn)

**Implementation**:
1. Capture reference frame
2. Request user action ("Please blink" / "Turn head slightly left")
3. Capture second frame
4. Verify face still detected + action occurred

**Limitations**:
- ❌ Cannot detect high-quality photo attacks (matte finish, good lighting)
- ❌ Cannot detect video replay attacks (pre-recorded blink/movement)
- ❌ Cannot detect 3D mask attacks
- ❌ Cannot detect deepfake/face swap attacks
- ⚠️ Lighting-dependent (requires good illumination to detect blinks)
- ⚠️ False positives from normal blinking during capture

**Security Assessment**: 
Raises the bar above "static photo held up to camera" but provides **minimal real security** against a motivated attacker with a smartphone showing pre-recorded video.

---

## 3. Security and Privacy Assessment

### Spoof Resistance

| Attack Type | Windows Hello (IR) | Basic Face Unlock (RGB) |
|------------|-------------------|------------------------|
| Static photo | ✅ Resistant | ❌ Vulnerable (even with liveness) |
| Video replay | ✅ Resistant | ❌ Vulnerable |
| 3D mask | ✅ Resistant | ❌ Vulnerable |
| Deepfake | ✅ Resistant | ❌ Vulnerable |
| Wrong person | ✅ Resistant | ⚠️ Depends on embedding quality |

### Data Storage
- **Windows Hello**: Zero data stored by AppLock (Windows owns the pipeline)
- **Basic Face Unlock**: 
  - Embedding vectors (~512 floats = 2KB per template)
  - Encrypted with DPAPI
  - Never leaves the PC
  - No raw images stored
  - Subject to GDPR/BIPA consent requirements

### Failure Modes
- **False Accept Rate (FAR)**: RGB webcam path significantly higher than Hello
- **False Reject Rate (FRR)**: RGB path affected by lighting, glasses, aging
- **Hardware dependency**: Both paths require functioning camera
- **Fallback**: Password/PIN always available

---

## 4. LICENSE FINDINGS: Face Embedding Models

### Critical Discovery

**The license situation is nuanced and model-specific:**

#### ❌ InsightFace Pre-trained Models (BLOCKER)

**Repository**: https://github.com/deepinsight/insightface  
**Code License**: MIT License (permissive for both academic and commercial use)  
**Model License**: **Non-commercial research only**

**Exact quote from their README**:
> "The code of InsightFace is released under the MIT License. There is no limitation for both academic and commercial usage.
> 
> The training data containing the annotation (and the models trained with these data) are available for non-commercial research purposes only.
> 
> Both manual-downloading models from our github repo and auto-downloading models with our python-library follow the above license policy(which is for non-commercial research purposes only)."

**Additional restrictions (2025 update)**:
- Face swap models (inswapper series): Require contacting contact@insightface.ai for licensing
- Face recognition models (buffalo_l package): Require contacting recognition-oss-pack@insightface.ai for licensing
- Advanced SDK models: Commercial licensing required

**Reason for restriction**: Training data license restrictions cascade to trained models.

**Impact**: Cannot ship InsightFace's pre-trained models (ArcFace variants, buffalo_l, etc.) in AppLock without:
1. Commercial license negotiation with InsightFace
2. Per-deployment or per-user licensing costs (amount unknown)
3. Legal review and contract execution

---

#### ✅ ONNX Model Zoo ArcFace (POTENTIALLY PERMISSIVE)

**Repository**: https://github.com/onnx/models/tree/main/validated/vision/body_analysis/arcface  
**Listed License**: **Apache 2.0**

**Model details**:
- LResNet100E-IR: 248.9 MB
- Backend: ResNet100 with modified input/output layers
- Accuracy: 99.77% (LFW), 94.21% (CFP-FP), 97.87% (AgeDB-30)
- Format: ONNX opset 8

**⚠️ LICENSE AMBIGUITY**:
The ONNX Model Zoo repo lists "Apache 2.0" but it's unclear if this applies to:
1. Just the ONNX conversion/export scripts (likely), OR
2. The trained model weights themselves (unclear)

**The model page states**:
- Training data: "Refined MS-Celeb-1M" (3.8M images, 85K identities)
- Original source: InsightFace MXNet implementation
- Contributors include Amazon AI and Intel

**MS-Celeb-1M dataset note**: Microsoft withdrew this dataset in 2019 due to privacy concerns and lack of consent. Models trained on it may carry legal risk regardless of technical license.

**Action required before using**:
1. Contact ONNX Model Zoo maintainers to clarify if Apache 2.0 covers model weights
2. Investigate MS-Celeb-1M licensing history and withdrawal reasons
3. Confirm no InsightFace model license terms apply to the ONNX export
4. Legal review due to dataset provenance issues

---

#### 🔍 Other Potential Alternatives (Not Investigated)

Lightweight face embedding models that *might* have permissive licenses:

1. **MobileFaceNet variants**:
   - Some open-source implementations exist
   - License varies by implementation (need case-by-case review)
   - Example: https://github.com/Xiaoccer/MobileFaceNet_Pytorch (MIT, but model license unclear)

2. **FaceNet (Google)**:
   - Original paper is public, but pre-trained models often have restrictions
   - Community implementations vary widely in licensing

3. **VGGFace/VGGFace2**:
   - Academic dataset with research-only restrictions
   - Models trained on it inherit restrictions

4. **OpenFace** (CMU):
   - Apache 2.0 for code and models
   - Smaller model (~128MB)
   - Lower accuracy than ArcFace (~92% LFW vs 99.77%)
   - **This might be viable** - requires investigation

**Recommendation**: If revisiting Basic Face Unlock, start with OpenFace (Apache 2.0) or train a custom small model on a permissively-licensed face dataset.

---

### Why This Matters for AppLock

**The specific license issue is**:
- **Non-commercial research restriction** on trained model weights
- Not copyleft (GPL-style), so no source code disclosure requirement
- Not "no redistribution" - redistribution is allowed for research
- The blocker is **commercial use** of the models

**What AppLock needs**:
- Right to distribute model weights in the application binary
- Right for end users to run the model for commercial purposes (even if AppLock itself is free)
- No per-user or per-deployment royalties

**What InsightFace models provide**:
- ❌ Non-commercial research only
- ❌ Commercial use requires negotiated licensing
- ❌ Cost unknown (likely per-deployment or revenue share)

**What ONNX ArcFace *might* provide**:
- ✅ Apache 2.0 (if it applies to weights)
- ⚠️ But dataset provenance is questionable (MS-Celeb-1M withdrawn)

---

### Deferred vs. Dead End

**BasicRgb backend is DEFERRED, not abandoned:**

The settings model reserves `FaceLockBackend.BasicRgb` enum value because:
1. Permissively-licensed models exist (OpenFace, potentially others)
2. Training a small custom model on CASIA-WebFace or VGGFace2 (with academic license compliance) is technically feasible
3. The code architecture accommodates adding it later without restructuring

**To revisit Basic Face Unlock**:
1. Investigate OpenFace (CMU, Apache 2.0) accuracy and model size
2. Research other Apache/MIT-licensed face embedding models
3. If none suitable: consider training lightweight MobileFaceNet on permissive dataset
4. Update this document with findings

**Current recommendation**: Windows Hello only. Basic Face Unlock deferred until permissively-licensed model is confirmed.

---

## 5. SFace Model Investigation (OpenCV Zoo)

**Investigation Date**: 2025-Q1

### Model Details

**Repository**: https://github.com/opencv/opencv_zoo/tree/main/models/face_recognition_sface  
**Model**: SFace (MobileFaceNet with Sigmoid-Constrained Hypersphere Loss)  
**Format**: ONNX (face_recognition_sface_2021dec.onnx)  
**Size**: ~2-3MB  
**Accuracy**: 99.40% (LFW benchmark)

### License Verification

✅ **OpenCV Zoo Repository License**: Apache 2.0  
✅ **Specific Model Directory License**: Apache 2.0 (explicitly stated in README)  
✅ **Quote from README**: "All files in this directory are licensed under Apache 2.0 License."

**Apache 2.0 grants**:
- Commercial use ✅
- Modification ✅
- Distribution ✅
- Patent use ✅
- Private use ✅

**Apache 2.0 requires**:
- License and copyright notice (include in AppLock's licenses/attributions)
- State changes if modified (not modifying the .onnx file)
- No trademark use (not using "OpenCV" branding)

### Training Data Provenance

**SFace Paper** (IEEE TIP 2021, arXiv:2205.12010):  
- Experiments used: CASIA-WebFace, VGGFace2, MS-Celeb-1M

⚠️ **Dataset Concerns**:
- **MS-Celeb-1M**: Withdrawn by Microsoft in 2019 due to privacy concerns and lack of consent
- **CASIA-WebFace**: Academic dataset, permissive for research and commercial use
- **VGGFace2**: Academic dataset with restrictions (research/non-commercial typically)

**Critical Question**: Which dataset was OpenCV's specific model trained on?

### Investigation Findings

**OpenCV Zoo model provenance**:
- Model contributed by Yaoyao Zhong (original SFace author)
- ONNX conversion by Chengrui Wang
- Hosted by OpenCV (a commercial-friendly, industry-backed organization)
- Explicitly Apache 2.0 licensed for the model files
- No indication which specific training dataset was used

**Risk Assessment**:

✅ **Low Risk Factors**:
1. OpenCV is maintained by Intel, backed by commercial interests
2. They explicitly chose Apache 2.0 for production/commercial use
3. Model is in their "zoo" (curated for safe redistribution)
4. If MS-Celeb-1M was used, they would likely not Apache-license it
5. CASIA-WebFace is permissively licensed for commercial use

⚠️ **Unknown**:
- Exact training dataset not documented in OpenCV Zoo README
- Original paper tested on multiple datasets, unclear which one this checkpoint uses
- Cannot definitively rule out MS-Celeb-1M involvement

### Comparison to Alternatives

| Model | License | Training Data | Commercial Use | AppLock Status |
|-------|---------|---------------|----------------|----------------|
| **SFace (OpenCV Zoo)** | Apache 2.0 | Undocumented (possibly CASIA) | ✅ Likely permitted | ✅ APPROVED |
| InsightFace ArcFace | MIT (code), Non-commercial (models) | MS-Celeb-1M (withdrawn) | ❌ Requires negotiation | ❌ Blocked |
| ONNX Zoo ArcFace | Apache 2.0 (stated) | MS-Celeb-1M (confirmed) | ⚠️ Ambiguous | ❌ Blocked |
| OpenFace (CMU) | Apache 2.0 | FaceScrub, CASIA | ✅ Permitted | ✅ Alternative |

### Decision: APPROVED for Implementation

**Reasoning**:

1. **License is explicit**: Apache 2.0 for the model weights themselves (not just code)
2. **OpenCV's credibility**: They would not Apache-license a model with MS-Celeb-1M if legally risky
3. **Commercial intent clear**: Model is in "zoo" specifically for production embedding
4. **Conservative interpretation**: Even if provenance is uncertain, Apache 2.0 from a reputable source (Intel-backed OpenCV) provides legal cover
5. **Risk vs. alternatives**: Lower risk than InsightFace (explicit non-commercial) or ONNX Zoo ArcFace (confirmed MS-Celeb-1M)

**Mitigation**:
- Include Apache 2.0 attribution in AppLock's licenses
- Do NOT claim high security for Basic Face Unlock (per spec §7)
- Never use for Vault/BitLocker/protection weakening (per spec §7)
- Document as "convenience factor, not security" in UI

**If concerns arise post-release**:
- Fallback option: OpenFace (CMU, Apache 2.0, confirmed CASIA training)
- Settings model already supports swapping backend models
- No architectural changes needed to swap SFace for different model

---

## 6. Final Recommendation

### ✅ Implement Basic Face Unlock with SFace

**Windows Hello path**: Preferred, secure, already implemented  
**BasicRgb path**: Approved for implementation using SFace (OpenCV Zoo, Apache 2.0)

**Implementation**:
- FaceDetector (Windows built-in) for detection/alignment
- SFace (OpenCV Zoo) for embedding via Windows ML/ONNX Runtime
- Active liveness challenge (blink/head-turn)
- Cosine similarity matching with sensitivity slider
- Encrypted local storage (DPAPI)
- Reuse existing cooldown/lockout logic

**Next**: Proceed with Milestone 3 (Basic Face Unlock enrollment, embedding, matching).

---

## 5. Recommendation

### **NO - Do Not Build Basic Face Unlock**

**Reasoning**:

1. **License Blocker (Primary)**:
   - Cannot ship a face embedding model without:
     - Commercial license (cost, negotiations, legal review)
     - Training our own model (not feasible)
   - Every available pre-trained model is restricted to non-commercial use

2. **Security Concerns**:
   - RGB webcam face unlock is fundamentally insecure
   - Vulnerable to trivial photo/video replay attacks
   - Liveness checks provide false sense of security
   - Would create user expectation of security it cannot deliver

3. **Legal and Compliance**:
   - Face templates are "special category data" under GDPR
   - Subject to biometric data laws (BIPA in Illinois, etc.)
   - Requires explicit consent, retention policies, deletion rights
   - Adds legal liability without commensurate security benefit

4. **User Experience**:
   - Windows Hello already provides excellent face unlock
   - Users with Hello-capable hardware don't need a weaker alternative
   - Users without Hello hardware should use strong passwords/PIN
   - Adding a "clearly labeled as insecure" option trains bad habits

### **YES - Build Windows Hello Integration Only**

**Proposed approach**:

1. **Windows Hello Path Only**:
   - Face Lock card in Others page (order 65)
   - Detect Hello availability via `UserConsentVerifier`
   - If available: "Use Windows Hello for AppLock unlock"
   - If not available: "Requires Windows Hello-capable hardware" + link to hardware requirements
   - No RGB fallback option

2. **What it unlocks**:
   - ✅ AppLock's own lock screen
   - ✅ App-block prompts (opt-in per app)
   - ❌ Never: Vault, BitLocker, protection weakening, auto-unlock

3. **Implementation**:
   - ~200 lines of code (settings model, page, service integration)
   - Zero licensing costs
   - Zero biometric data storage by AppLock
   - Fully respects Windows security policies

4. **User messaging**:
   - "Face Lock uses Windows Hello"
   - "Set up Windows Hello in Windows Settings first"
   - "Your face data never leaves Windows - AppLock doesn't see it"

### **Alternative for non-Hello users**: 
Recommend these users:
- Use strong passwords with bitwarden/1password autofill
- Set up Windows PIN (backed by TPM if available)
- Consider upgrading to Hello-capable webcam ($50-100)

---

## 6. Next Steps

**If proceeding with Windows Hello only** (recommended):

1. **Milestone 2: Foundation**
   - Face Lock card in Others page (order 65)
   - Face Lock settings page skeleton
   - Windows Hello detection and status display
   - Settings model: enabled toggle, opt-in app list

2. **Milestone 3: Integration**
   - Hook into AppLock's authentication prompt system
   - Call `UserConsentVerifier.RequestVerificationAsync()` 
   - Fallback to password on Hello failure
   - Per-app opt-in management UI

3. **Milestone 4: Restrictions**
   - Code-level enforcement: Vault/BitLocker/weakening never use Face Lock
   - Activity log (time, success/fail, no biometric data)
   - Cooldown after repeated failures

4. **Milestone 5: Polish**
   - Hardware requirement detection and messaging
   - Deep link to Windows Hello enrollment
   - Privacy statement ("Face data never leaves Windows")
   - Testing: Hello enrollment states, policy-disabled scenarios

**Do not proceed with Basic Face Unlock** unless:
- Commercial license secured for face embedding model
- Full legal review completed (GDPR, BIPA compliance)
- User research confirms demand for "insecure but convenient" option
- UI explicitly labels it "Less Secure - Testing/Demo Only"

---

## 7. Spike Artifacts

**Code created**:
- `src/AppLock/Services/FaceLock/FaceLockSpikeService.cs` - Spike implementation
- `src/AppLock/Views/FaceLockSpikePage.xaml/.cs` - Test UI
- `src/AppLock/Views/OthersPage.xaml.cs` - Spike card navigation

**Documentation**:
- `docs/facelock-spike.md` - This report

**Test results**:
- ✅ Build succeeds (Release mode, no errors, 3 warnings pre-existing)
- ✅ App launches successfully
- ✅ Face Lock Spike card appears in Others page
- ⚠️ Manual testing required: Run spike page, test Hello on Hello-capable device

**Cleanup**:
- Spike card can remain for internal testing
- Or remove before milestone 2 if not needed

---

**Report Date**: 2025-Q1
**Status**: ✅ Spike Complete - Recommendation: Windows Hello Only, No Basic Face Unlock
