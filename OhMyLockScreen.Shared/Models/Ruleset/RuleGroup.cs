// SPDX-License-Identifier: LGPL-3.0-only
// Adapted from ClassIsland.Core, LGPL-3.0.
using System.Collections.ObjectModel;
using System.Text.Json.Serialization;

using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Core.Models.Ruleset;
using OhMyLockScreen.Shared.Attributes.Schema;

namespace OhMyLockScreen.Shared.Models.Ruleset;

/// <summary>
/// 代表一个规则组。
/// </summary>
public class RuleGroup : ObservableObject, IRuleState
{
    private ObservableCollection<Rule> _rules = new();
    private RulesetLogicalMode _mode = RulesetLogicalMode.And;
    private bool _isReversed = false;
    private bool _isEnabled = true;
    private int _state = 0;

    /// <summary>
    /// 规则条目。
    /// </summary>
    public ObservableCollection<Rule> Rules
    {
        get => _rules;
        set
        {
            if (Equals(value, _rules)) return;
            _rules = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// 判断模式。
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
    [SchemaAnnotation("为 true 时对该分组的逻辑判定结果执行逻辑非（NOT）取反。")]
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
    /// 是否启用规则集。
    /// </summary>
    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (value == _isEnabled) return;
            _isEnabled = value;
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
