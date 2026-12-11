namespace StreamVideo.Libs.Http
{
    /// <summary>
    /// Simple structure to wrap file name and byte content
    /// </summary>
    internal readonly struct FileWrapper
    {
        public readonly string FileName;
        public readonly byte[] FileContent;

        public FileWrapper(string fileName, byte[] fileContent)
        {
            FileName = fileName;
            FileContent = fileContent;
        }
    }
}