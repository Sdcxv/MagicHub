using System;
using System.Runtime.InteropServices;

namespace HwCharge
{
    internal enum NahimicAudioMode
    {
        Unavailable = -1,
        Smart = 0,          // 智能自动（Smart Profile）
        Communication = 1,  // 会议人声（人声+8dB、关环绕混响、开压限）
        Music = 2,          // 音乐增强（关环绕、低音+6dB、高音+4dB）
        PureOff = 3         // 纯净直通（关 Nahimic 味精，保留 2048-tap 扬声器硬件防破音校准）
    }

    /// <summary>
    /// 通过本机 NahimicAPO4API.dll 原生 COM 接口 (INSControl + INSApplication) 热切换音效：
    /// 经真机实测验证：走 OpenDefaultApplication -> INSApplication.SetProfile + kSet_RenderState，
    /// 全部返回 S_OK (0x00000000)，零音频断流、免管理员权限、严格释放全部 COM 句柄。
    /// </summary>
    internal static class NahimicController
    {
        private static readonly Guid GuidMusic         = new Guid("77f15d10-d6b9-11e7-8f1a-0800200c9a66");
        private static readonly Guid GuidCommunication = new Guid("77f18420-d6b9-11e7-8f1a-0800200c9a66");
        private static readonly Guid GuidSmart         = new Guid("8ac497f0-3975-4018-a9ef-b08cf31379bd");
        private const int SettingRenderState = 10; // kSet_RenderState

        [ComImport, Guid("7e4ef2c1-2862-11e9-b56e-0800200c9a66")]
        private class NSControlClass { }

        [ComImport, Guid("7e4ef2c0-2862-11e9-b56e-0800200c9a66"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
        private interface INSControl
        {
            [PreserveSig] int GetStreamCount(out int pnCount);
            [PreserveSig] int GetApplicationCount(out int pnCount);
            [PreserveSig] int GetApplication(int nIndex, [MarshalAs(UnmanagedType.Interface)] out object ppApplication);
            [PreserveSig] int AddApplication([MarshalAs(UnmanagedType.BStr)] string szName, [MarshalAs(UnmanagedType.Interface)] out object ppApplication);
            [PreserveSig] int RemoveApplication([MarshalAs(UnmanagedType.Interface)] object pApplication);
            [PreserveSig] int OpenApplication([MarshalAs(UnmanagedType.BStr)] string szApplicationFileName, [MarshalAs(UnmanagedType.Interface)] out object ppApplication);
            [PreserveSig] int OpenDefaultApplication([MarshalAs(UnmanagedType.Interface)] out object ppApplication);
            [PreserveSig] int GetProfileCount(out int pnCount);
            [PreserveSig] int GetProfile(int nIndex, [MarshalAs(UnmanagedType.Interface)] out object ppProfile);
            [PreserveSig] int AddProfile([MarshalAs(UnmanagedType.BStr)] string szName, [MarshalAs(UnmanagedType.Interface)] out object ppProfile);
            [PreserveSig] int RemoveProfile([MarshalAs(UnmanagedType.Interface)] object pProfile);
            [PreserveSig] int OpenProfile(ref Guid Id, [MarshalAs(UnmanagedType.Interface)] out object ppProfile);
            [PreserveSig] int OpenDefaultProfile([MarshalAs(UnmanagedType.Interface)] out object ppProfile);
            [PreserveSig] int OpenStore([MarshalAs(UnmanagedType.Interface)] out object ppStore);
            [PreserveSig] int GetSettingSource(int eSetting, out int peSource);
            [PreserveSig] int GetVUMeterEnergy(int eAudioChannel, int eDevice, out float pfEnergy);
            [PreserveSig] int GetNahimicFormFactorOverride([MarshalAs(UnmanagedType.BStr)] string bstrMMDeviceId, out int pVal);
            [PreserveSig] int SetNahimicFormFactorOverride([MarshalAs(UnmanagedType.BStr)] string bstrMMDeviceId, int val);
            [PreserveSig] int RegisterNotificationClient([MarshalAs(UnmanagedType.Interface)] out object ppNotificationClient);
            [PreserveSig] int UnregisterNotificationClient([MarshalAs(UnmanagedType.Interface)] object pNotificationClient);
            [PreserveSig] int OpenApplicationById(ref Guid Id, [MarshalAs(UnmanagedType.Interface)] out object ppApplication);
            [PreserveSig] int DuplicateProfile(ref Guid sourceId, [MarshalAs(UnmanagedType.Interface)] out object ppNewProfile);
            [PreserveSig] int OpenEqPresetStore([MarshalAs(UnmanagedType.BStr)] string szName, [MarshalAs(UnmanagedType.Interface)] out object ppStore);
            [PreserveSig] int AddEqPreset([MarshalAs(UnmanagedType.BStr)] string szName);
            [PreserveSig] int GetCaptureEqPresetCount(out int plCount);
            [PreserveSig] int GetCaptureEqPresetName(int lIndex, [MarshalAs(UnmanagedType.BStr)] out string pszName);
            [PreserveSig] int SetCurrentCaptureEqPreset([MarshalAs(UnmanagedType.BStr)] string szName);
            [PreserveSig] int GetCurrentCaptureEqPreset([MarshalAs(UnmanagedType.BStr)] out string pszName);
            [PreserveSig] int SetUseGlobalProfile([MarshalAs(UnmanagedType.VariantBool)] bool bUseGlobalProfile);
            [PreserveSig] int GetUseGlobalProfile([MarshalAs(UnmanagedType.VariantBool)] out bool pbUseGlobalProfile);
            [PreserveSig] int AddProfileFromGUID([MarshalAs(UnmanagedType.BStr)] string szName, ref Guid Id, [MarshalAs(UnmanagedType.Interface)] out object ppProfile);
            [PreserveSig] int SetGlobalProfile([MarshalAs(UnmanagedType.Interface)] object pProfile);
            [PreserveSig] int GetGlobalProfile([MarshalAs(UnmanagedType.Interface)] out object ppProfile);
            [PreserveSig] int AddApplicationWithId([MarshalAs(UnmanagedType.BStr)] string szName, ref Guid Id, [MarshalAs(UnmanagedType.Interface)] out object ppApplication);
            [PreserveSig] int Initialize([MarshalAs(UnmanagedType.BStr)] string szProductId);
        }

        [ComImport, Guid("a108d081-10d7-11e4-9191-0800200c9a66"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
        private interface INSApplication
        {
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.BStr)] out string pszId);
            [PreserveSig] int GetExeName([MarshalAs(UnmanagedType.BStr)] out string pszName);
            [PreserveSig] int GetFullPath([MarshalAs(UnmanagedType.BStr)] out string pszFullPath);
            [PreserveSig] int GetName([MarshalAs(UnmanagedType.BStr)] out string pszName);
            [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.BStr)] out string pszIconPath);
            [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.BStr)] string szIconPath);
            [PreserveSig] int GetProfile([MarshalAs(UnmanagedType.Interface)] out object ppProfile);
            [PreserveSig] int SetProfile([MarshalAs(UnmanagedType.Interface)] object pProfile);
        }

        [ComImport, Guid("a108d080-10d7-11e4-9191-0800200c9a66"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
        private interface INSProfile
        {
            [PreserveSig] int GetId(out Guid pId);
            [PreserveSig] int GetName([MarshalAs(UnmanagedType.BStr)] out string pszName);
        }

        [ComImport, Guid("1191fcbc-ad6e-4991-992c-ca966df163bc"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
        private interface INSStore
        {
            [PreserveSig] int GetSettingCount(out int pnCount);
            [PreserveSig] int GetSetting(int nIndex, [MarshalAs(UnmanagedType.Interface)] out object ppSetting);
            [PreserveSig] int OpenSetting(int eSetting, [MarshalAs(UnmanagedType.Interface)] out object ppSetting);
        }

        [ComImport, Guid("a108d082-10d7-11e4-9191-0800200c9a66"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
        private interface INSSetting
        {
            [PreserveSig] int GetSetting(out int peSetting);
            [PreserveSig] int GetType_(out int peType);
            [PreserveSig] int GetState([MarshalAs(UnmanagedType.VariantBool)] out bool pvbState);
            [PreserveSig] int GetClass(out int peClass);
            [PreserveSig] int GetDevice(out int peDevice);
            [PreserveSig] int GetSource(out int peSource);
            [PreserveSig] int GetName([MarshalAs(UnmanagedType.BStr)] out string psName);
            [PreserveSig] int GetBoolTraits([MarshalAs(UnmanagedType.VariantBool)] out bool pvbDef);
            [PreserveSig] int GetLongTraits(out int plDef, out int plMin, out int plMax);
            [PreserveSig] int GetFloatTraits(out float pfDef, out float pfMin, out float pfMax);
            [PreserveSig] int GetBoolSetting([MarshalAs(UnmanagedType.VariantBool)] out bool pvbValue);
            [PreserveSig] int GetLongSetting(out int plValue);
            [PreserveSig] int GetFloatSetting(out float pfValue);
            [PreserveSig] int GetStringSetting([MarshalAs(UnmanagedType.BStr)] out string psValue);
            [PreserveSig] int GetFltArraySetting(IntPtr pFloatArray);
            [PreserveSig] int GetFltCoupleArraySetting(IntPtr pfCplArray);
            [PreserveSig] int GetStringArraySetting(IntPtr pbstrStringArray);
            [PreserveSig] int GetByteArraySetting(IntPtr pByteArray);
            [PreserveSig] int SetBoolSetting([MarshalAs(UnmanagedType.VariantBool)] bool bValue);
        }

        private static INSControl CreateAndInit()
        {
            INSControl ctrl = (INSControl)(new NSControlClass());
            try
            {
                if (ctrl.Initialize("A-Volute.Nahimic") != 0)
                {
                    Marshal.ReleaseComObject(ctrl);
                    return null;
                }
                return ctrl;
            }
            catch
            {
                Marshal.ReleaseComObject(ctrl);
                throw;
            }
        }

        public static NahimicAudioMode ReadCurrentMode()
        {
            INSControl ctrl = null;
            object storeObj = null;
            object settingObj = null;
            object appObj = null;
            object profObj = null;
            try
            {
                ctrl = CreateAndInit();
                if (ctrl == null) return NahimicAudioMode.Unavailable;

                // 1. 先检查 RenderState（纯净关音效）
                if (ctrl.OpenStore(out storeObj) == 0 && storeObj != null)
                {
                    INSStore store = (INSStore)storeObj;
                    if (store.OpenSetting(SettingRenderState, out settingObj) == 0 && settingObj != null)
                    {
                        INSSetting setting = (INSSetting)settingObj;
                        bool renderOn;
                        if (setting.GetBoolSetting(out renderOn) == 0 && !renderOn)
                        {
                            return NahimicAudioMode.PureOff;
                        }
                    }
                }

                // 2. 从 DefaultApplication 读取当前生效 Profile
                if (ctrl.OpenDefaultApplication(out appObj) == 0 && appObj != null)
                {
                    INSApplication app = (INSApplication)appObj;
                    if (app.GetProfile(out profObj) == 0 && profObj != null)
                    {
                        INSProfile prof = (INSProfile)profObj;
                        Guid id;
                        if (prof.GetId(out id) == 0)
                        {
                            if (id == GuidCommunication) return NahimicAudioMode.Communication;
                            if (id == GuidMusic)         return NahimicAudioMode.Music;
                            if (id == GuidSmart)         return NahimicAudioMode.Smart;
                        }
                    }
                }
                return NahimicAudioMode.Unavailable;
            }
            catch
            {
                return NahimicAudioMode.Unavailable;
            }
            finally
            {
                if (profObj != null)    Marshal.ReleaseComObject(profObj);
                if (appObj != null)     Marshal.ReleaseComObject(appObj);
                if (settingObj != null) Marshal.ReleaseComObject(settingObj);
                if (storeObj != null)   Marshal.ReleaseComObject(storeObj);
                if (ctrl != null)       Marshal.ReleaseComObject(ctrl);
            }
        }

        public static bool ApplyMode(NahimicAudioMode mode)
        {
            if (mode == NahimicAudioMode.Unavailable) return false;
            INSControl ctrl = null;
            object storeObj = null;
            object settingObj = null;
            object appObj = null;
            object profObj = null;
            try
            {
                ctrl = CreateAndInit();
                if (ctrl == null) return false;

                // 1. 控制 RenderState（PureOff 关味精，保留 2048-tap 防破音校准）
                bool wantRenderOn = (mode != NahimicAudioMode.PureOff);
                if (ctrl.OpenStore(out storeObj) == 0 && storeObj != null)
                {
                    INSStore store = (INSStore)storeObj;
                    if (store.OpenSetting(SettingRenderState, out settingObj) == 0 && settingObj != null)
                    {
                        INSSetting setting = (INSSetting)settingObj;
                        if (setting.SetBoolSetting(wantRenderOn) != 0)
                            return false;
                    }
                }

                if (mode == NahimicAudioMode.PureOff)
                {
                    return true;
                }

                // 2. 通过 DefaultApplication 切换 Profile（本机实测 0x00000000 零断流热生效）
                Guid targetId = (mode == NahimicAudioMode.Communication) ? GuidCommunication
                              : (mode == NahimicAudioMode.Music)         ? GuidMusic
                              : GuidSmart;

                if (ctrl.OpenDefaultApplication(out appObj) == 0 && appObj != null &&
                    ctrl.OpenProfile(ref targetId, out profObj) == 0 && profObj != null)
                {
                    INSApplication app = (INSApplication)appObj;
                    return app.SetProfile(profObj) == 0;
                }
                return false;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (profObj != null)    Marshal.ReleaseComObject(profObj);
                if (appObj != null)     Marshal.ReleaseComObject(appObj);
                if (settingObj != null) Marshal.ReleaseComObject(settingObj);
                if (storeObj != null)   Marshal.ReleaseComObject(storeObj);
                if (ctrl != null)       Marshal.ReleaseComObject(ctrl);
            }
        }
    }
}
