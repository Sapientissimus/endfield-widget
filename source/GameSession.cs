using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;

namespace EndfieldWidget {
  struct GameClockReading {
    public TimeSpan Awake,Sleep;
    public bool DelayedSample;
  }
  static class GameClock {
    [DllImport("kernel32.dll")] static extern ulong GetTickCount64();
    [DllImport("kernel32.dll")] static extern bool QueryUnbiasedInterruptTime(out ulong time);
    public static GameClockReading Read() {
      ulong before=GetTickCount64();
      ulong awake;
      // Unlike wall time or Stopwatch, unbiased interrupt time excludes sleep and hibernation.
      if(!QueryUnbiasedInterruptTime(out awake))throw new InvalidOperationException("The awake clock is unavailable.");
      ulong after=GetTickCount64();
      long uptime=checked((long)after*TimeSpan.TicksPerMillisecond);
      return new GameClockReading {
        Awake=TimeSpan.FromTicks((long)awake),
        Sleep=TimeSpan.FromTicks(Math.Max(0,uptime-(long)awake)),
        DelayedSample=after-before>250
      };
    }
  }
  static class GameWindow {
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr window,int command);
    public static DateTimeOffset? Started() {
      Process[] games=null;try {
        games=Process.GetProcessesByName("Endfield");int session;using(var self=Process.GetCurrentProcess())session=self.SessionId;
        DateTimeOffset? earliest=null;foreach(var p in games)try{if(p.SessionId==session){var start=new DateTimeOffset(p.StartTime.ToUniversalTime());if(!earliest.HasValue || start<earliest)earliest=start;}}catch{}
        return earliest;
      }catch{return null;}finally{if(games!=null)foreach(var p in games)p.Dispose();}
    }
    public static bool Focus() {
      Process[] games=null;try {
        games=Process.GetProcessesByName("Endfield");int session;using(var self=Process.GetCurrentProcess())session=self.SessionId;
        foreach(var p in games)try{IntPtr handle=p.MainWindowHandle;if(p.SessionId==session && handle!=IntPtr.Zero && DesktopNative.IsWindowVisible(handle)){if(IsIconic(handle))ShowWindowAsync(handle,9);return SetForegroundWindow(handle);}}catch{}
        return false;
      }catch{return false;}finally{if(games!=null)foreach(var p in games)p.Dispose();}
    }
  }
  partial class Widget {
    Func<DateTimeOffset?> gameStartProbe;
    Func<uint?> gameIdentityProbe;
    Func<bool> gameFocuser;
    DateTimeOffset? gameStartedAt;
    bool approximateSession;
    Func<GameClockReading> gameClockProbe=GameClock.Read;
    TimeSpan gameElapsedBase,gameAwakeBaseline;
    uint? gameSessionProcessId;
    GameClockReading? lastGameClock;
    bool gameResumeReconciled;
    bool ObserveGameClock(GameClockReading clock) {
      // A thread preempted between the two clock reads can look like a sleep.
      // Compare the next prompt sample with the previous reliable one instead.
      if(clock.DelayedSample)return false;
      bool slept=lastGameClock.HasValue && clock.Sleep-lastGameClock.Value.Sleep>TimeSpan.FromMilliseconds(250);
      lastGameClock=clock;return slept;
    }
    void ObserveSession(bool wasRunning,bool? observed,DateTimeOffset now,GameClockReading clock) {
      if(!gameActivity.Running){gameStartedAt=null;gameSessionProcessId=null;return;}
      if(observed!=true)return;
      DateTimeOffset? actual=null;try{actual=gameStartProbe==null?null:gameStartProbe();}catch{}
      uint? process=null;try{process=gameIdentityProbe==null?null:gameIdentityProbe();}catch{}
      bool sameProcess=process.HasValue && process==gameSessionProcessId;
      bool changedProcess=process.HasValue && gameSessionProcessId.HasValue && !sameProcess;
      bool changedStart=actual.HasValue && gameStartedAt.HasValue &&
        (approximateSession?actual.Value>gameStartedAt.Value:actual.Value!=gameStartedAt.Value);
      bool newSession=!wasRunning || !gameStartedAt.HasValue || changedProcess || changedStart;
      if(newSession || (actual.HasValue && approximateSession && !sameProcess)) {
        gameStartedAt=actual??now;approximateSession=!actual.HasValue;
        gameElapsedBase=now-gameStartedAt.Value;if(gameElapsedBase<TimeSpan.Zero)gameElapsedBase=TimeSpan.Zero;
        gameAwakeBaseline=clock.Awake;
      }else if(actual.HasValue && approximateSession) {
        // Recover the age at our original observation, retaining only awake time since then.
        // Never apply the previous process's sleep history to a new creation identity.
        var initialAge=gameStartedAt.Value-actual.Value;
        if(initialAge>TimeSpan.Zero)gameElapsedBase+=initialAge;
        gameStartedAt=actual;approximateSession=false;
      }
      if(process.HasValue)gameSessionProcessId=process;
    }
    string SessionElapsed() {
      if(!gameStartedAt.HasValue)return "";
      var span=gameElapsedBase+gameClockProbe().Awake-gameAwakeBaseline;if(span<TimeSpan.Zero)span=TimeSpan.Zero;
      return (approximateSession?"≈":"")+(span.TotalHours>=1?((int)span.TotalHours).ToString()+":"+span.Minutes.ToString("00")+":"+span.Seconds.ToString("00"):((int)span.TotalMinutes).ToString("00")+":"+span.Seconds.ToString("00"));
    }
    void PaintSession() {
      string elapsed=SessionElapsed();bool show=config.ShowSessionTime && gameActivity.Running && elapsed.Length>0;
      foreach(string name in new[]{"SessionLabel","CompactSessionLabel"}){var text=Find<TextBlock>(name);text.Text=L.T("In game · ")+elapsed;text.Visibility=show?Visibility.Visible:Visibility.Collapsed;}
      if(gameActivity.Running && gameLaunchError.Length==0) {
        string hint=L.T("Return to game")+(show?" · "+elapsed:"");
        foreach(string name in new[]{"PlayButton","CompactPlayButton","MicroPlayButton"})Find<Button>(name).ToolTip=hint;
        if(trayGamePlay!=null)trayGamePlay.ToolTipText=hint;
      }
    }
  }
}
