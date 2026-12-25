using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace NegiCraftLauncher.Core.Auth;

/// <summary>
/// Persists the account list. Microsoft accounts round-trip through the same store so the
/// OAuth flow can be added later without changing how accounts are kept.
/// </summary>
public sealed class AccountStore
{
    private sealed class Document
    {
        public List<GameAccount> Accounts { get; set; } = new();
        public string? CurrentId { get; set; }
    }

    private readonly string _path;
    private readonly List<GameAccount> _accounts = new();

    public IReadOnlyList<GameAccount> Accounts => _accounts;
    public GameAccount? Current { get; private set; }

    public AccountStore(string? path = null)
    {
        _path = path ?? NclPaths.AccountsFile;
    }

    public void Load()
    {
        _accounts.Clear();
        Current = null;

        Document? doc = null;
        if (File.Exists(_path))
        {
            try
            {
                doc = NclJson.Deserialize<Document>(File.ReadAllText(_path));
            }
            catch (Exception)
            {
                doc = null;
            }
        }

        var needsUpgradeSave = false;
        if (doc is not null)
        {
            foreach (var account in doc.Accounts.Where(a => !string.IsNullOrWhiteSpace(a.Id)))
            {
                if (account.Type is GameAccountType.Microsoft or GameAccountType.External)
                {
                    if ((!string.IsNullOrEmpty(account.AccessToken) && !TokenProtector.IsProtected(account.AccessToken)) ||
                        (!string.IsNullOrEmpty(account.RefreshToken) && !TokenProtector.IsProtected(account.RefreshToken)))
                    {
                        needsUpgradeSave = OperatingSystem.IsWindows();
                    }

                    account.AccessToken = TokenProtector.Unprotect(account.AccessToken);
                    account.RefreshToken = TokenProtector.Unprotect(account.RefreshToken);
                }

                _accounts.Add(account);
            }

            Current = _accounts.FirstOrDefault(a => a.Id == doc.CurrentId);
        }

        if (Current is null)
        {
            Current = _accounts.FirstOrDefault();
        }

        if (needsUpgradeSave)
        {
            Save();
        }
    }

    public void Save()
    {
        var serialised = _accounts.Select(ToPersistedCopy).ToList();
        var doc = new Document { Accounts = serialised, CurrentId = Current?.Id };
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, NclJson.Serialize(doc));
    }

    private static GameAccount ToPersistedCopy(GameAccount account)
    {
        if (account.Type is not (GameAccountType.Microsoft or GameAccountType.External)) return account;

        return new GameAccount
        {
            Id = account.Id,
            Name = account.Name,
            Type = account.Type,
            AccessToken = TokenProtector.Protect(account.AccessToken),
            RefreshToken = TokenProtector.Protect(account.RefreshToken),
            Xuid = account.Xuid,
            ClientId = account.ClientId,
            AuthServerUrl = account.AuthServerUrl,
            ExpiresAt = account.ExpiresAt,
            SkinUrl = account.SkinUrl,
            IsSlimSkin = account.IsSlimSkin,
        };
    }

    public GameAccount AddOffline(string playerName)
    {
        var existing = _accounts.FirstOrDefault(a =>
            a.Type == GameAccountType.Offline &&
            string.Equals(a.Name, playerName, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            SetCurrent(existing);
            return existing;
        }

        var account = OfflineAccountFactory.Create(playerName);
        _accounts.Add(account);
        SetCurrent(account);
        Save();
        return account;
    }

    public void Add(GameAccount account)
    {
        _accounts.RemoveAll(a => a.Id == account.Id);
        _accounts.Add(account);
        SetCurrent(account);
        Save();
    }

    public void Update(GameAccount account)
    {
        var index = _accounts.FindIndex(a => a.Id == account.Id);
        if (index < 0)
        {
            _accounts.Add(account);
        }
        else
        {
            var wasCurrent = ReferenceEquals(Current, _accounts[index]) || Current?.Id == account.Id;
            _accounts[index] = account;
            if (wasCurrent) Current = account;
        }

        Save();
    }

    public void Remove(GameAccount account)
    {
        if (_accounts.Remove(account))
        {
            if (ReferenceEquals(Current, account))
            {
                Current = _accounts.FirstOrDefault();
            }

            Save();
        }
    }

    public void SetCurrent(GameAccount? account)
    {
        Current = account;
        Save();
    }
}
