#nullable enable
using System.Threading;
using System.Threading.Tasks;

namespace Tatehama_Interlocking_Panel.PointTrials;

/// <summary>選択した駅の扱いを確認し、駅扱への切替を要求する。</summary>
public interface ITrialStationControlPanel
{
    /// <summary>駅扱なら true、集中扱なら false、確認できない場合は null を返す。</summary>
    bool? IsStationControl(string station);

    /// <summary>駅扱への切替操作を送信する。</summary>
    Task<bool> RequestStationControlAsync(string station, CancellationToken token);
}
