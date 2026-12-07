using System;
using System.Collections.Generic;

namespace AppLock.Models;

public class CameraSettings
{
    public bool AccessMethodDeviceDisable { get; set; } = false; // false = privacy switch (default)
    public bool KeepApplying { get; set; } = true;
    public bool ApplyDefaultProfileOnStart { get; set; } = true;
    public bool PreviewAutoStart { get; set; } = false;
    public int PreviewIdleStopMinutes { get; set; } = 5;
    public bool SnapshotsEnabled { get; set; } = true;
    public string SnapshotFolder { get; set; } = "";
    public bool NotifyOnUse { get; set; } = false;
    public bool NotifyOnlyUnknownApps { get; set; } = true;
    public List<string> AllowedApps { get; set; } = new();
    public int UsageLogDays { get; set; } = 30;
    public List<TimeBlock> BlockSchedule { get; set; } = new();
    public Dictionary<string, string> Hotkeys { get; set; } = new();
    public Dictionary<string, CameraState> Cameras { get; set; } = new();
    public List<CameraAppRule> AppRules { get; set; } = new();
    public bool VirtualCameraEnabled { get; set; } = false;
}

public class CameraState
{
    public string DefaultProfileId { get; set; } = "";
    public string ActiveProfileId { get; set; } = "";
    public List<CameraProfile> Profiles { get; set; } = new();
}

public class CameraProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Name { get; set; } = "";
    public Dictionary<string, PropValue> Values { get; set; } = new();
    public CameraOrientation Orientation { get; set; } = new();
    public FillLight Fill { get; set; } = new();
    public bool PreviewMirror { get; set; } = false;
    public bool ShowGrid { get; set; } = false;
}

public class PropValue
{
    public double Value { get; set; }
    public bool Auto { get; set; }
}

public class CameraOrientation
{
    public bool FlipHorizontal { get; set; }
    public bool FlipVertical { get; set; }
    public int Rotate { get; set; } // 0, 90, 180, 270
}

public class FillLight
{
    public bool Enabled { get; set; }
    public int Brightness { get; set; } = 80;
    public int ColorTemperature { get; set; } = 5000;
    public bool AutoStart { get; set; }
}

public class CameraAppRule
{
    public string ExePath { get; set; } = "";
    public string ProfileId { get; set; } = "";
}
