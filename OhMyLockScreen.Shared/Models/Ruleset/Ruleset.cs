// SPDX-License-Identifier: LGPL-3.0-only
// Adapted from ClassIsland.Core, LGPL-3.0.
using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using OhMyLockScreen.Core.Models.Ruleset;
using OhMyLockScreen.Shared.Abstractions.Services;

using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Attributes.Schema;

namespace OhMyLockScreen.Shared.Models.Ruleset;

/// <summary>
/// 代表一个包含若干个规则的规则集。要判定规则集是否生效，需要使用<see cref="IRulesetService"/>。
/// </summary>
public class Ruleset : ObservableObject, IRuleState
{
    private RulesetLogicalMode _mode = RulesetLogicalMode.Or;
    private bool _isReversed = false;
    private ObservableCollection<RuleGroup> _groups = [new() { Rules = [new()] }];
    private int _state = 0;

    /// <summary>
    /// 逻辑模式。
    /// </summary>
    public RulesetLogicalMode Mode
    {
        get => _mode;
        set
        {
            if (value == _mode) return;
            _mode = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// 是否反转判断。
    /// </summary>
    [SchemaAnnotation("为 true 时对整套规则集的逻辑判定结果执行逻辑非（NOT）取反。")]
    public bool IsReversed
    {
        get => _isReversed;
        set
        {
            if (value == _isReversed) return;
            _isReversed = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// 规则分组
    /// </summary>
    public ObservableCollection<RuleGroup> Groups
    {
        get => _groups;
        set
        {
            if (Equals(value, _groups)) return;
            _groups = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// 满足状态
    /// </summary>
    [JsonIgnore]
    public int State
    {
        get => _state;
        set
        {
            if (value == _state) return;
            _state = value;
            OnPropertyChanged();
        }
    }
}

