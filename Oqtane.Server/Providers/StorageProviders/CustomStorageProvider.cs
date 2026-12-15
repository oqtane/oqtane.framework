using System;
using System.Linq;
using Microsoft.AspNetCore.Hosting;
using Oqtane.Infrastructure;
using Oqtane.Models;
using Oqtane.Repository;
using Oqtane.Shared;

namespace Oqtane.Providers
{
    public class CustomStorageProvider : PublicStorageProvider
    {
        private const string RootFolderName = "Custom";
        private readonly IFolderRepository _folderRepository;
        private readonly ISettingRepository _settingRepository;
        private readonly IWebHostEnvironment _environment;
        private string _folderPath;

        public CustomStorageProvider(
            ISettingRepository settingRepository,
            IWebHostEnvironment environment,
            IFolderRepository folderRepository,
            ITenantManager tenantManager,
            IStorageProviderFactory storageProviderFactory,
            ILogManager logger) : base(environment, folderRepository, tenantManager, storageProviderFactory, logger)
        {
            _folderRepository = folderRepository;
            _settingRepository = settingRepository;
            _environment = environment;
        }

        public override string DisplayName => "Local Server Custom Folder Storage";

        public override string SettingControlType => "Oqtane.Modules.Admin.Files.CustomStorageProviderSettingsControl, Oqtane.Client";

        public override void Initialize(int folderId)
        {
            base.Initialize(folderId);

            var settings = _settingRepository.GetSettings(EntityNames.Folder, folderId);
            if (settings.Any(item => item.SettingName == "FolderPath"))
            {
                _folderPath = settings.First(item => item.SettingName == "FolderPath").SettingValue;
                if(!_folderPath.IsPathOrFileValid())
                {
                    _folderPath = string.Empty;
                }
            }
        }

        protected override string GetFolderPath(Folder folder, string folderPath)
        {
            if (folder != null)
            {
                return Utilities.PathCombine(_environment.ContentRootPath, RootFolderName, _folderPath);
            }
            return "";
        }

        protected override string GetFolderPath(int siteId, string folderPath)
        {
            return GetFolderPath(_folderRepository.GetFolder(siteId, folderPath), folderPath);
        }
    }
}
