using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace KellysJOINCHECK
{
    // Minimal, dependency-free 7z reader for host-linked mod releases.
    // Supports Copy, LZMA, LZMA2, BCJ (x86), BCJ2 and 7zAES (AES-256 + SHA-256
    // key derivation), plain or encoded (and encrypted) headers, and solid
    // folders. Every extracted file is checked against its stored CRC32.
    internal sealed class SevenZipEntry
    {
        internal string Name="";
        internal long Size;
        internal bool Directory,HasStream;
        internal uint? Crc;
        internal int Folder=-1;
        internal long Offset;
    }

    internal sealed class SevenZipArchive
    {
        internal const long MaxEntries=4096,MaxHeaderBytes=64L*1024*1024,MaxUnpackBytes=2L*1024*1024*1024;
        internal const int MaxDictionary=256*1024*1024;
        private static readonly byte[] Signature={(byte)'7',(byte)'z',0xBC,0xAF,0x27,0x1C};
        private readonly string path,password,scratch;
        private readonly List<Folder> folders=new List<Folder>();
        private readonly List<long> packSizes=new List<long>();
        private long packPosition;
        internal readonly List<SevenZipEntry> Entries=new List<SevenZipEntry>();

        private sealed class Coder
        {
            internal byte[] Method=Array.Empty<byte>();
            internal int InStreams=1,OutStreams=1;
            internal byte[] Properties=Array.Empty<byte>();
        }
        private sealed class Folder
        {
            internal readonly List<Coder> Coders=new List<Coder>();
            internal readonly List<KeyValuePair<int,int>> Bindings=new List<KeyValuePair<int,int>>(); // in index -> out index
            internal readonly List<int> PackedStreams=new List<int>();
            internal long[] UnpackSizes=Array.Empty<long>();
            internal uint? Crc;
            internal int FirstPackStream;
            internal int UnpackStreams=1;
            internal int TotalIn=>Coders.Sum(c=>c.InStreams);
            internal int TotalOut=>Coders.Sum(c=>c.OutStreams);
            internal long UnpackSize
            {
                get
                {
                    for(int i=UnpackSizes.Length-1;i>=0;i--)if(Bindings.All(b=>b.Value!=i))return UnpackSizes[i];
                    throw new InvalidDataException("The 7z folder has no output.");
                }
            }
        }

        // scratch: a folder for large temporary decode buffers.
        internal SevenZipArchive(string path,string password,string scratch)
        {
            this.path=path;this.password=password??"";this.scratch=scratch;
            using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            var start=new byte[32];
            if(file.Read(start,0,32)!=32||!start.Take(6).SequenceEqual(Signature))throw new InvalidDataException("Not a 7z archive.");
            long offset=BitConverter.ToInt64(start,12),size=BitConverter.ToInt64(start,20);
            uint crc=BitConverter.ToUInt32(start,28);
            if(BitConverter.ToUInt32(start,8)!=Crc32.Compute(start,12,20))throw new InvalidDataException("The 7z start header is damaged.");
            if(offset<0||size<=0||size>MaxHeaderBytes||32+offset+size>file.Length)throw new InvalidDataException("The 7z header is outside the file.");
            var header=new byte[size];file.Position=32+offset;ReadExactly(file,header);
            if(Crc32.Compute(header,0,header.Length)!=crc)throw new InvalidDataException("The 7z header is damaged.");
            for(int depth=0;;depth++)
            {
                var reader=new HeaderReader(header);
                int id=reader.Byte();
                if(id==0x01){ReadHeader(reader);break;}
                if(id!=0x17||depth>3)throw new InvalidDataException("Unsupported 7z header.");
                // Encoded header: decode its single folder, then parse again.
                ReadStreamsInfo(reader);
                if(folders.Count==0)throw new InvalidDataException("The encoded 7z header is empty.");
                long length=folders[0].UnpackSize;
                if(length<=0||length>MaxHeaderBytes)throw new InvalidDataException("The 7z header is too large.");
                using(var decoded=new MemoryStream())
                {
                    DecodeFolder(0,decoded,length);
                    header=decoded.ToArray();
                }
                uint? headerCrc=folders[0].Crc;
                if(headerCrc.HasValue&&Crc32.Compute(header,0,header.Length)!=headerCrc.Value)throw new InvalidDataException(this.password.Length>0?"Wrong 7z password or damaged archive.":"The 7z header is damaged.");
                folders.Clear();packSizes.Clear();packPosition=0;
            }
        }

        // Extracts one entry to `output`, verifying its CRC32.
        internal void Extract(SevenZipEntry entry,Stream output)
        {
            if(entry==null||!Entries.Contains(entry))throw new ArgumentException("Unknown 7z entry.");
            if(!entry.HasStream){if(entry.Crc.HasValue&&entry.Crc.Value!=0)throw new InvalidDataException("Invalid empty 7z entry.");return;}
            var folder=folders[entry.Folder];
            string temporary=Path.Combine(scratch,Guid.NewGuid().ToString("N")+".7z.tmp");
            try
            {
                using(var decoded=new FileStream(temporary,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,1<<16,FileOptions.DeleteOnClose))
                {
                    DecodeFolder(entry.Folder,decoded,folder.UnpackSize);
                    if(decoded.Length!=folder.UnpackSize)throw new InvalidDataException("The 7z data is truncated.");
                    if(folder.Crc.HasValue)
                    {
                        decoded.Position=0;
                        if(Crc32.Compute(decoded,decoded.Length)!=folder.Crc.Value)throw new InvalidDataException(password.Length>0?"Wrong 7z password or damaged archive.":"The 7z data is damaged.");
                    }
                    decoded.Position=entry.Offset;
                    var crc=new Crc32();var buffer=new byte[1<<16];long left=entry.Size;
                    while(left>0)
                    {
                        int read=decoded.Read(buffer,0,(int)Math.Min(buffer.Length,left));
                        if(read<=0)throw new InvalidDataException("The 7z data is truncated.");
                        crc.Update(buffer,0,read);output.Write(buffer,0,read);left-=read;
                    }
                    if(entry.Crc.HasValue&&crc.Value!=entry.Crc.Value)throw new InvalidDataException(password.Length>0?"Wrong 7z password or damaged archive.":"The 7z file is damaged.");
                }
            }
            finally{try{if(File.Exists(temporary))File.Delete(temporary);}catch(IOException){}catch(UnauthorizedAccessException){}}
        }

        // ---- header parsing ---------------------------------------------
        private sealed class HeaderReader
        {
            private readonly byte[] data;internal int Position;
            internal HeaderReader(byte[] data){this.data=data;}
            internal int Byte(){if(Position>=data.Length)throw new InvalidDataException("The 7z header is truncated.");return data[Position++];}
            internal byte[] Bytes(long count)
            {
                if(count<0||count>data.Length-Position)throw new InvalidDataException("The 7z header is truncated.");
                var result=new byte[count];Array.Copy(data,Position,result,0,count);Position+=(int)count;return result;
            }
            internal ulong Number()
            {
                int first=Byte();int mask=0x80;ulong value=0;
                for(int i=0;i<8;i++)
                {
                    if((first&mask)==0){ulong high=(ulong)(first&(mask-1));value|=high<<(8*i);return value;}
                    value|=(ulong)Byte()<<(8*i);mask>>=1;
                }
                return value;
            }
            internal int Count(long max){ulong value=Number();if(value>(ulong)max)throw new InvalidDataException("A 7z header count is too large.");return (int)value;}
            internal long Size(){ulong value=Number();if(value>(ulong)long.MaxValue/2)throw new InvalidDataException("A 7z size is too large.");return (long)value;}
            internal uint UInt32(){var b=Bytes(4);return BitConverter.ToUInt32(b,0);}
            internal bool[] Bits(int count)
            {
                var result=new bool[count];int mask=0,current=0;
                for(int i=0;i<count;i++){if(mask==0){current=Byte();mask=0x80;}result[i]=(current&mask)!=0;mask>>=1;}
                return result;
            }
            internal bool[] Defined(int count){int all=Byte();if(all!=0){var r=new bool[count];for(int i=0;i<count;i++)r[i]=true;return r;}return Bits(count);}
            internal void Skip(long count){Bytes(count);}
        }

        private void ReadHeader(HeaderReader reader)
        {
            subSizes.Clear();subCrcs.Clear();
            int id=reader.Byte();
            if(id==0x02){SkipProperties(reader);id=reader.Byte();}
            if(id==0x03){throw new InvalidDataException("Unsupported 7z additional streams.");}
            if(id==0x04){ReadStreamsInfo(reader);id=reader.Byte();}
            var sizes=new List<long>();var crcs=new List<uint?>();
            SubStreams(sizes,crcs);
            if(id==0x05){ReadFiles(reader,sizes,crcs);id=reader.Byte();}
            else if(sizes.Count>0)throw new InvalidDataException("The 7z archive has no file list.");
            if(id!=0x00)throw new InvalidDataException("Unsupported 7z header property.");
        }
        private static void SkipProperties(HeaderReader reader){while(true){int type=reader.Byte();if(type==0)return;reader.Skip(reader.Size());}}

        private readonly List<long> subSizes=new List<long>();
        private readonly List<uint?> subCrcs=new List<uint?>();
        private void SubStreams(List<long> sizes,List<uint?> crcs){sizes.AddRange(subSizes);crcs.AddRange(subCrcs);}

        private void ReadStreamsInfo(HeaderReader reader)
        {
            int id=reader.Byte();
            if(id==0x06){ReadPackInfo(reader);id=reader.Byte();}
            if(id==0x07){ReadUnpackInfo(reader);id=reader.Byte();}
            subSizes.Clear();subCrcs.Clear();
            if(id==0x08){ReadSubStreams(reader);id=reader.Byte();}
            else foreach(var folder in folders){subSizes.Add(folder.UnpackSize);subCrcs.Add(folder.Crc);}
            if(id!=0x00)throw new InvalidDataException("Unsupported 7z stream property.");
        }
        private void ReadPackInfo(HeaderReader reader)
        {
            packPosition=reader.Size();int count=reader.Count(MaxEntries);
            int id=reader.Byte();
            if(id==0x09){for(int i=0;i<count;i++)packSizes.Add(reader.Size());id=reader.Byte();}
            if(id==0x0A){var defined=reader.Defined(count);for(int i=0;i<count;i++)if(defined[i])reader.UInt32();id=reader.Byte();}
            if(id!=0x00||packSizes.Count!=count)throw new InvalidDataException("Invalid 7z pack information.");
        }
        private void ReadUnpackInfo(HeaderReader reader)
        {
            if(reader.Byte()!=0x0B)throw new InvalidDataException("Invalid 7z folder information.");
            int count=reader.Count(MaxEntries);
            if(reader.Byte()!=0)throw new InvalidDataException("Unsupported external 7z folders.");
            int pack=0;
            for(int i=0;i<count;i++)
            {
                var folder=new Folder {FirstPackStream=pack};
                int coders=reader.Count(32);
                for(int c=0;c<coders;c++)
                {
                    int flags=reader.Byte();
                    if((flags&0x80)!=0)throw new InvalidDataException("Unsupported 7z alternative methods.");
                    var coder=new Coder {Method=reader.Bytes(flags&0x0F)};
                    if((flags&0x10)!=0){coder.InStreams=reader.Count(32);coder.OutStreams=reader.Count(32);}
                    if((flags&0x20)!=0)coder.Properties=reader.Bytes(reader.Size());
                    folder.Coders.Add(coder);
                }
                int bindings=folder.TotalOut-1;
                for(int b=0;b<bindings;b++)folder.Bindings.Add(new KeyValuePair<int,int>(reader.Count(64),reader.Count(64)));
                int packed=folder.TotalIn-bindings;
                if(packed<1)throw new InvalidDataException("Invalid 7z folder bindings.");
                if(packed==1){for(int s=0;s<folder.TotalIn;s++)if(folder.Bindings.All(x=>x.Key!=s)){folder.PackedStreams.Add(s);break;}}
                else for(int s=0;s<packed;s++)folder.PackedStreams.Add(reader.Count(64));
                if(folder.PackedStreams.Count!=packed)throw new InvalidDataException("Invalid 7z packed streams.");
                pack+=packed;folders.Add(folder);
            }
            if(reader.Byte()!=0x0C)throw new InvalidDataException("Invalid 7z unpack sizes.");
            foreach(var folder in folders){folder.UnpackSizes=new long[folder.TotalOut];for(int s=0;s<folder.TotalOut;s++)folder.UnpackSizes[s]=reader.Size();}
            int id=reader.Byte();
            if(id==0x0A){var defined=reader.Defined(folders.Count);for(int i=0;i<folders.Count;i++)if(defined[i])folders[i].Crc=reader.UInt32();id=reader.Byte();}
            if(id!=0x00)throw new InvalidDataException("Invalid 7z unpack information.");
            if(pack>packSizes.Count)throw new InvalidDataException("The 7z folders need missing packed data.");
        }
        private void ReadSubStreams(HeaderReader reader)
        {
            foreach(var folder in folders)folder.UnpackStreams=1;
            int id=reader.Byte();
            if(id==0x0D){foreach(var folder in folders)folder.UnpackStreams=reader.Count(MaxEntries);id=reader.Byte();}
            var known=new List<bool>();
            foreach(var folder in folders)
            {
                if(folder.UnpackStreams==0)continue;
                long sum=0;
                for(int i=1;i<folder.UnpackStreams;i++)
                {
                    long size=0;
                    if(id==0x09)size=reader.Size();
                    subSizes.Add(size);sum+=size;
                }
                if(sum>folder.UnpackSize)throw new InvalidDataException("Invalid 7z file sizes.");
                subSizes.Add(folder.UnpackSize-sum);
            }
            if(id==0x09)id=reader.Byte();
            foreach(var folder in folders)
                for(int i=0;i<folder.UnpackStreams;i++)
                {
                    bool fromFolder=folder.UnpackStreams==1&&folder.Crc.HasValue;
                    subCrcs.Add(fromFolder?folder.Crc:null);known.Add(fromFolder);
                }
            if(id==0x0A)
            {
                int missing=known.Count(k=>!k);var defined=reader.Defined(missing);int index=0;
                for(int i=0;i<subCrcs.Count;i++)if(!known[i]){if(defined[index])subCrcs[i]=reader.UInt32();index++;}
                id=reader.Byte();
            }
            if(id!=0x00)throw new InvalidDataException("Invalid 7z file streams.");
        }
        private void ReadFiles(HeaderReader reader,List<long> sizes,List<uint?> crcs)
        {
            int count=reader.Count(MaxEntries);
            bool[] empty=new bool[count],emptyFile=Array.Empty<bool>();
            var names=new string[count];
            while(true)
            {
                int type=reader.Byte();if(type==0)break;
                long size=reader.Size();int start=reader.Position;
                switch(type)
                {
                    case 0x0E:empty=reader.Bits(count);break;
                    case 0x0F:emptyFile=reader.Bits(empty.Count(e=>e));break;
                    case 0x11:
                    {
                        if(reader.Byte()!=0)throw new InvalidDataException("Unsupported external 7z names.");
                        var text=Encoding.Unicode.GetString(reader.Bytes(size-1));
                        var parts=text.Split('\0');
                        if(parts.Length<count)throw new InvalidDataException("Invalid 7z file names.");
                        for(int i=0;i<count;i++)names[i]=parts[i];
                        break;
                    }
                    default:reader.Skip(size);break;
                }
                if(reader.Position!=start+size)throw new InvalidDataException("Invalid 7z file property.");
            }
            int stream=0,folder=0,inFolder=0;long offset=0;int emptyIndex=0;
            for(int i=0;i<count;i++)
            {
                // Stored separators vary by creator; expose forward slashes.
                var entry=new SevenZipEntry {Name=(names[i]??"").Replace('\\','/')};
                if(empty[i])
                {
                    bool isFile=emptyIndex<emptyFile.Length&&emptyFile[emptyIndex];emptyIndex++;
                    entry.Directory=!isFile;entry.Size=0;entry.HasStream=false;
                }
                else
                {
                    while(folder<folders.Count&&inFolder>=folders[folder].UnpackStreams){folder++;inFolder=0;offset=0;}
                    if(folder>=folders.Count||stream>=sizes.Count)throw new InvalidDataException("The 7z file list does not match its data.");
                    entry.HasStream=true;entry.Folder=folder;entry.Offset=offset;entry.Size=sizes[stream];entry.Crc=crcs[stream];
                    offset+=entry.Size;stream++;inFolder++;
                }
                Entries.Add(entry);
            }
        }

        // ---- decoding ------------------------------------------------------
        private static void ReadExactly(Stream input,byte[] buffer)
        {
            int offset=0;
            while(offset<buffer.Length){int read=input.Read(buffer,offset,buffer.Length-offset);if(read<=0)throw new EndOfStreamException();offset+=read;}
        }

        private void DecodeFolder(int index,Stream output,long expected)
        {
            var folder=folders[index];
            if(expected<0||expected>MaxUnpackBytes)throw new InvalidDataException("The 7z data is too large.");
            long start=32+packPosition;for(int i=0;i<folder.FirstPackStream;i++)start+=packSizes[i];
            var disposables=new List<IDisposable>();
            try
            {
                int final=-1;
                for(int i=0;i<folder.TotalOut;i++)if(folder.Bindings.All(b=>b.Value!=i)){final=i;break;}
                using var stream=OutStream(folder,final,start,disposables);
                Copy(stream,output,expected);
            }
            finally{foreach(var d in disposables)d.Dispose();}
        }
        private static void Copy(Stream input,Stream output,long length)
        {
            var buffer=new byte[1<<16];
            while(length>0)
            {
                int read=input.Read(buffer,0,(int)Math.Min(buffer.Length,length));
                if(read<=0)throw new InvalidDataException("The 7z data is truncated.");
                output.Write(buffer,0,read);length-=read;
            }
        }
        // Returns the stream for folder output stream `outIndex`.
        private Stream OutStream(Folder folder,int outIndex,long packStart,List<IDisposable> disposables)
        {
            int coderIndex=0,firstOut=0,firstIn=0;
            for(;coderIndex<folder.Coders.Count;coderIndex++)
            {
                var c=folder.Coders[coderIndex];
                if(outIndex<firstOut+c.OutStreams)break;
                firstOut+=c.OutStreams;firstIn+=c.InStreams;
            }
            if(coderIndex>=folder.Coders.Count)throw new InvalidDataException("Invalid 7z coder graph.");
            var coder=folder.Coders[coderIndex];
            if(coder.OutStreams!=1)throw new InvalidDataException("Unsupported 7z coder.");
            var inputs=new Stream[coder.InStreams];
            for(int i=0;i<coder.InStreams;i++)
            {
                int inIndex=firstIn+i;
                var bound=folder.Bindings.Where(b=>b.Key==inIndex).ToArray();
                if(bound.Length==1)inputs[i]=OutStream(folder,bound[0].Value,packStart,disposables);
                else
                {
                    int packed=folder.PackedStreams.IndexOf(inIndex);
                    if(packed<0)throw new InvalidDataException("Invalid 7z coder graph.");
                    long offset=packStart;for(int p=0;p<packed;p++)offset+=packSizes[folder.FirstPackStream+p];
                    var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,1<<16);disposables.Add(file);
                    if(offset+packSizes[folder.FirstPackStream+packed]>file.Length)throw new InvalidDataException("The 7z data is truncated.");
                    file.Position=offset;
                    inputs[i]=new Bounded(file,packSizes[folder.FirstPackStream+packed]);
                }
            }
            long size=folder.UnpackSizes[outIndex];
            var result=Decoder(coder,inputs,size,disposables);
            disposables.Add(result);
            return result;
        }
        private Stream Decoder(Coder coder,Stream[] inputs,long size,List<IDisposable> disposables)
        {
            string id=BitConverter.ToString(coder.Method);
            switch(id)
            {
                case "00":return new Bounded(inputs[0],size);
                case "03-01-01":return Materialise(output=>Lzma.Decode(inputs[0],output,coder.Properties,size),size,disposables);
                case "21":return Materialise(output=>Lzma.DecodeLzma2(inputs[0],output,coder.Properties,size),size,disposables);
                case "03-03-01-03":return Materialise(output=>Branch.X86(inputs[0],output,size),size,disposables);
                case "03-03-01-1B":
                    if(inputs.Length!=4)throw new InvalidDataException("Invalid 7z BCJ2 streams.");
                    return Materialise(output=>Branch.Bcj2(inputs[0],inputs[1],inputs[2],inputs[3],output,size),size,disposables);
                case "06-F1-07-01":
                    if(password.Length==0)throw new InvalidDataException("This 7z archive needs a password.");
                    return new Bounded(Aes7z.Decrypt(inputs[0],coder.Properties,password,disposables),size);
                default:throw new InvalidDataException("Unsupported 7z compression method "+id+".");
            }
        }
        // Decoders write to a buffer (memory when small, a temporary file
        // otherwise); the result is then read by the next coder.
        private Stream Materialise(Action<Stream> decode,long size,List<IDisposable> disposables)
        {
            if(size<0||size>MaxUnpackBytes)throw new InvalidDataException("The 7z data is too large.");
            Stream buffer=size<=16*1024*1024?(Stream)new MemoryStream((int)size)
                :new FileStream(Path.Combine(scratch,Guid.NewGuid().ToString("N")+".7z.tmp"),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,1<<16,FileOptions.DeleteOnClose);
            disposables.Add(buffer);
            decode(buffer);
            if(buffer.Length!=size)throw new InvalidDataException("The 7z data size is wrong.");
            buffer.Position=0;
            return new Bounded(buffer,size,false);
        }

        // A read-only window onto part of a stream.
        private sealed class Bounded : Stream
        {
            private readonly Stream inner;private long left;private readonly bool own;
            internal Bounded(Stream inner,long length,bool own=false){this.inner=inner;left=length;this.own=own;}
            public override int Read(byte[] buffer,int offset,int count)
            {
                if(left<=0)return 0;
                int read=inner.Read(buffer,offset,(int)Math.Min(count,left));
                left-=read;return read;
            }
            public override bool CanRead=>true;public override bool CanSeek=>false;public override bool CanWrite=>false;
            public override long Length=>throw new NotSupportedException();public override long Position{get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
            public override void Flush(){}
            public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
            public override void SetLength(long value)=>throw new NotSupportedException();
            public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
            protected override void Dispose(bool disposing){if(disposing&&own)inner.Dispose();base.Dispose(disposing);}
        }
    }

    internal sealed class Crc32
    {
        private static readonly uint[] table=Table();
        private uint value=0xFFFFFFFF;
        internal uint Value=>value^0xFFFFFFFF;
        private static uint[] Table()
        {
            var t=new uint[256];
            for(uint i=0;i<256;i++){uint c=i;for(int k=0;k<8;k++)c=(c&1)!=0?0xEDB88320^(c>>1):c>>1;t[i]=c;}
            return t;
        }
        internal void Update(byte[] data,int offset,int count){for(int i=offset;i<offset+count;i++)value=table[(value^data[i])&0xFF]^(value>>8);}
        internal static uint Compute(byte[] data,int offset,int count){var c=new Crc32();c.Update(data,offset,count);return c.Value;}
        internal static uint Compute(Stream input,long length)
        {
            var c=new Crc32();var buffer=new byte[1<<16];
            while(length>0){int read=input.Read(buffer,0,(int)Math.Min(buffer.Length,length));if(read<=0)throw new EndOfStreamException();c.Update(buffer,0,read);length-=read;}
            return c.Value;
        }
    }

    // 7zAES: AES-256-CBC, key = SHA-256 iterated 2^cycles over salt,
    // UTF-16LE password and a 64-bit counter.
    internal static class Aes7z
    {
        internal static Stream Decrypt(Stream input,byte[] properties,string password,List<IDisposable> disposables)
        {
            if(properties.Length<1)throw new InvalidDataException("Invalid 7z encryption properties.");
            int first=properties[0],cycles=first&0x3F;
            byte[] salt=Array.Empty<byte>(),iv=new byte[16];
            if((first&0xC0)!=0)
            {
                if(properties.Length<2)throw new InvalidDataException("Invalid 7z encryption properties.");
                int second=properties[1];
                int saltSize=((first>>7)&1)+(second>>4),ivSize=((first>>6)&1)+(second&0x0F);
                if(properties.Length<2+saltSize+ivSize||ivSize>16)throw new InvalidDataException("Invalid 7z encryption properties.");
                salt=properties.Skip(2).Take(saltSize).ToArray();
                Array.Copy(properties,2+saltSize,iv,0,ivSize);
            }
            if(cycles>24&&cycles!=0x3F)throw new InvalidDataException("The 7z key derivation is too expensive.");
            var key=Key(salt,Encoding.Unicode.GetBytes(password),cycles);
            var aes=Aes.Create();disposables.Add(aes);
            aes.Mode=CipherMode.CBC;aes.Padding=PaddingMode.None;aes.KeySize=256;aes.Key=key;aes.IV=iv;
            var decryptor=aes.CreateDecryptor();disposables.Add(decryptor);
            return new CryptoStream(input,decryptor,CryptoStreamMode.Read);
        }
        internal static byte[] Key(byte[] salt,byte[] password,int cycles)
        {
            if(cycles==0x3F)
            {
                var raw=new byte[32];
                Array.Copy(salt,0,raw,0,Math.Min(salt.Length,32));
                Array.Copy(password,0,raw,Math.Min(salt.Length,32),Math.Min(password.Length,32-Math.Min(salt.Length,32)));
                return raw;
            }
            var block=new byte[salt.Length+password.Length+8];
            Array.Copy(salt,0,block,0,salt.Length);Array.Copy(password,0,block,salt.Length,password.Length);
            int counter=salt.Length+password.Length;
            using var sha=SHA256.Create();
            long rounds=1L<<cycles;
            for(long round=0;round<rounds;round++)
            {
                long value=round;for(int b=0;b<8;b++){block[counter+b]=(byte)value;value>>=8;}
                sha.TransformBlock(block,0,block.Length,null,0);
            }
            sha.TransformFinalBlock(Array.Empty<byte>(),0,0);
            return sha.Hash!;
        }
    }

    // Branch-call filters.
    internal static class Branch
    {
        private static int ReadByte(Stream s){int b=s.ReadByte();if(b<0)throw new InvalidDataException("The 7z data is truncated.");return b;}

        internal static void Bcj2(Stream main,Stream call,Stream jump,Stream rc,Stream output,long size)
        {
            var probs=new ushort[2+256];for(int i=0;i<probs.Length;i++)probs[i]=1024;
            uint range=0xFFFFFFFF,code=0;
            for(int i=0;i<5;i++)code=(code<<8)|(uint)ReadByte(rc);
            var buffer=new byte[1<<16];int fill=0;long written=0;
            var input=new BufferedStream(main,1<<16);
            int previous=0;
            void Put(byte b){buffer[fill++]=b;if(fill==buffer.Length){output.Write(buffer,0,fill);fill=0;}written++;}
            while(written<size)
            {
                int b=input.ReadByte();
                if(b<0)throw new InvalidDataException("The 7z BCJ2 data is truncated.");
                Put((byte)b);
                if(!((b&0xFE)==0xE8||previous==0x0F&&(b&0xF0)==0x80)){previous=b;continue;}
                if(written>=size)break;
                int index=b==0xE8?previous:b==0xE9?256:257;
                uint bound=(range>>11)*probs[index];
                if(code<bound)
                {
                    range=bound;probs[index]+=(ushort)((2048-probs[index])>>5);
                    if(range<(1u<<24)){range<<=8;code=(code<<8)|(uint)ReadByte(rc);}
                    previous=b;
                }
                else
                {
                    range-=bound;code-=bound;probs[index]-=(ushort)(probs[index]>>5);
                    if(range<(1u<<24)){range<<=8;code=(code<<8)|(uint)ReadByte(rc);}
                    var source=b==0xE8?call:jump;
                    uint src=((uint)ReadByte(source)<<24)|((uint)ReadByte(source)<<16)|((uint)ReadByte(source)<<8)|(uint)ReadByte(source);
                    uint dest=src-(uint)(written+4);
                    for(int k=0;k<4&&written<size;k++)Put((byte)(dest>>(8*k)));
                    previous=(byte)(dest>>24);
                }
            }
            if(fill>0)output.Write(buffer,0,fill);
        }

        // BCJ x86 decoder (reference algorithm, whole buffer, start offset 0).
        internal static void X86(Stream input,Stream output,long size)
        {
            if(size>512L*1024*1024)throw new InvalidDataException("The 7z BCJ data is too large.");
            var buf=new byte[size];int offset=0;
            while(offset<size){int read=input.Read(buf,offset,(int)(size-offset));if(read<=0)throw new InvalidDataException("The 7z data is truncated.");offset+=read;}
            bool[] allowed={true,true,true,false,true,false,false,false};
            int[] bitNumber={0,1,2,2,3,3,3,3};
            int prevMask=0,prevPos=-1,end=buf.Length-5,i;
            for(i=0;i<=end;i++)
            {
                if((buf[i]&0xFE)!=0xE8)continue;
                prevPos=i-prevPos;
                if((prevPos&~3)!=0)prevMask=0;
                else
                {
                    prevMask=(prevMask<<(prevPos-1))&7;
                    if(prevMask!=0&&(!allowed[prevMask]||Test86MSByte(buf[i+4-bitNumber[prevMask]])))
                    {prevPos=i;prevMask=(prevMask<<1)|1;continue;}
                }
                prevPos=i;
                if(Test86MSByte(buf[i+4]))
                {
                    int src=buf[i+1]|(buf[i+2]<<8)|(buf[i+3]<<16)|(buf[i+4]<<24);
                    int dest;
                    while(true)
                    {
                        dest=src-(i+5);
                        if(prevMask==0)break;
                        int index=bitNumber[prevMask]*8;
                        if(!Test86MSByte((byte)((uint)dest>>(24-index))))break;
                        src=dest^((1<<(32-index))-1);
                    }
                    buf[i+1]=(byte)dest;buf[i+2]=(byte)((uint)dest>>8);buf[i+3]=(byte)((uint)dest>>16);buf[i+4]=(byte)~((((uint)dest>>24)&1)-1);
                    i+=4;
                }
                else prevMask=(prevMask<<1)|1;
            }
            output.Write(buf,0,buf.Length);
        }
        private static bool Test86MSByte(byte b)=>b==0||b==0xFF;
    }

    // LZMA / LZMA2 decoder (port of the public-domain LZMA SDK design).
    internal static class Lzma
    {
        private const int NumStates=12,MatchMinLen=2,PosStatesMax=16,NumLenToPosStates=4,NumAlignBits=4,StartPosModelIndex=4,EndPosModelIndex=14,NumFullDistances=128;

        private sealed class RangeDecoder
        {
            private readonly Stream input;internal uint Range,Code;
            internal RangeDecoder(Stream input){this.input=input;}
            internal void Init(){Code=0;Range=0xFFFFFFFF;for(int i=0;i<5;i++)Code=(Code<<8)|Next();}
            private uint Next(){int b=input.ReadByte();if(b<0)throw new InvalidDataException("The LZMA data is truncated.");return (uint)b;}
            internal uint DirectBits(int count)
            {
                uint result=0;
                for(int i=count;i>0;i--)
                {
                    Range>>=1;uint t=(Code-Range)>>31;Code-=Range&(t-1);result=(result<<1)|(1-t);
                    if(Range<(1u<<24)){Code=(Code<<8)|Next();Range<<=8;}
                }
                return result;
            }
            internal uint Bit(ref ushort prob)
            {
                uint bound=(Range>>11)*prob;uint bit;
                if(Code<bound){Range=bound;prob+=(ushort)((2048-prob)>>5);bit=0;}
                else{Range-=bound;Code-=bound;prob-=(ushort)(prob>>5);bit=1;}
                if(Range<(1u<<24)){Code=(Code<<8)|Next();Range<<=8;}
                return bit;
            }
        }
        private static uint Tree(RangeDecoder rc,ushort[] probs,int offset,int bits)
        {
            uint m=1;for(int i=0;i<bits;i++)m=(m<<1)+rc.Bit(ref probs[offset+m]);
            return m-(1u<<bits);
        }
        private static uint ReverseTree(RangeDecoder rc,ushort[] probs,int offset,int bits)
        {
            uint m=1,symbol=0;
            for(int i=0;i<bits;i++){uint bit=rc.Bit(ref probs[offset+m]);m=(m<<1)+bit;symbol|=bit<<i;}
            return symbol;
        }

        private sealed class Window
        {
            private readonly byte[] buffer;private readonly Stream output;
            private int pos,flushed;
            // Processed: bytes since the last dictionary reset (LZMA2), which
            // drives the position context and bounds match distances.
            internal long Total,Processed;
            internal Window(int size,Stream output){buffer=new byte[Math.Max(size,4096)];this.output=output;}
            internal int Size=>buffer.Length;
            internal void ResetDictionary(){Processed=0;}
            internal void Put(byte b){buffer[pos++]=b;Total++;Processed++;if(pos==buffer.Length){Flush();pos=0;flushed=0;}}
            internal byte Previous=>Processed==0?(byte)0:Get(0);
            internal byte Get(uint distance){int p=pos-(int)distance-1;if(p<0)p+=buffer.Length;return buffer[p];}
            internal void Copy(uint distance,int length)
            {
                int p=pos-(int)distance-1;if(p<0)p+=buffer.Length;
                for(;length>0;length--){buffer[pos++]=buffer[p++];Total++;Processed++;if(p==buffer.Length)p=0;if(pos==buffer.Length){Flush();pos=0;flushed=0;}}
            }
            internal bool Has(uint distance)=>distance<Processed&&distance<(uint)buffer.Length;
            internal void Flush(){if(pos>flushed){output.Write(buffer,flushed,pos-flushed);flushed=pos;}}
        }

        private sealed class State
        {
            internal int Lc,Lp,Pb;
            internal ushort[] IsMatch=new ushort[NumStates<<4],IsRep=new ushort[NumStates],IsRepG0=new ushort[NumStates],IsRepG1=new ushort[NumStates],IsRepG2=new ushort[NumStates],IsRep0Long=new ushort[NumStates<<4];
            internal ushort[] PosSlot=new ushort[NumLenToPosStates<<6],PosSpecial=new ushort[1+NumFullDistances-EndPosModelIndex],Align=new ushort[1<<NumAlignBits];
            internal ushort[] Literal=Array.Empty<ushort>();
            internal ushort[] Len=new ushort[2+2*PosStatesMax*8+256],RepLen=new ushort[2+2*PosStatesMax*8+256];
            internal int StateIndex;internal uint Rep0,Rep1,Rep2,Rep3;
            internal void Properties(int lc,int lp,int pb)
            {
                if(lc>8||lp>4||pb>4)throw new InvalidDataException("Invalid LZMA properties.");
                Lc=lc;Lp=lp;Pb=pb;Literal=new ushort[0x300<<(lc+lp)];
            }
            internal void Reset()
            {
                foreach(var array in new[]{IsMatch,IsRep,IsRepG0,IsRepG1,IsRepG2,IsRep0Long,PosSlot,PosSpecial,Align,Literal,Len,RepLen})for(int i=0;i<array.Length;i++)array[i]=1024;
                StateIndex=0;Rep0=Rep1=Rep2=Rep3=0;
            }
        }
        // Length coder layout: [0]=choice, [1]=choice2, low at 2+posState*8,
        // mid at 2+16*8+posState*8, high at 2+32*8.
        private static uint Length(RangeDecoder rc,ushort[] probs,int posState)
        {
            if(rc.Bit(ref probs[0])==0)return Tree(rc,probs,2+posState*8-1,3);
            if(rc.Bit(ref probs[1])==0)return 8+Tree(rc,probs,2+PosStatesMax*8+posState*8-1,3);
            return 16+Tree(rc,probs,2+2*PosStatesMax*8-1,8);
        }

        // Decodes `size` bytes, or stops early at an allowed end marker.
        private static void Run(RangeDecoder rc,State s,Window w,long size,bool allowEnd)
        {
            int pbMask=(1<<s.Pb)-1,lpMask=(1<<s.Lp)-1;
            long end=w.Total+size;
            while(w.Total<end)
            {
                int posState=(int)(w.Processed&pbMask);
                if(rc.Bit(ref s.IsMatch[(s.StateIndex<<4)+posState])==0)
                {
                    byte previous=w.Previous;
                    int offset=0x300*((((int)w.Processed&lpMask)<<s.Lc)+(previous>>(8-s.Lc)));
                    uint symbol=1;
                    if(s.StateIndex>=7)
                    {
                        uint match=w.Get(s.Rep0);
                        do
                        {
                            uint matchBit=(match>>7)&1;match<<=1;
                            uint bit=rc.Bit(ref s.Literal[offset+(int)(((1+matchBit)<<8)+symbol)]);
                            symbol=(symbol<<1)|bit;
                            if(matchBit!=bit){while(symbol<0x100)symbol=(symbol<<1)|rc.Bit(ref s.Literal[offset+(int)symbol]);break;}
                        }while(symbol<0x100);
                    }
                    else while(symbol<0x100)symbol=(symbol<<1)|rc.Bit(ref s.Literal[offset+(int)symbol]);
                    w.Put((byte)symbol);
                    s.StateIndex=s.StateIndex<4?0:s.StateIndex<10?s.StateIndex-3:s.StateIndex-6;
                    continue;
                }
                int length;
                if(rc.Bit(ref s.IsRep[s.StateIndex])!=0)
                {
                    if(w.Processed==0)throw new InvalidDataException("Invalid LZMA data.");
                    if(rc.Bit(ref s.IsRepG0[s.StateIndex])==0)
                    {
                        if(rc.Bit(ref s.IsRep0Long[(s.StateIndex<<4)+posState])==0)
                        {
                            s.StateIndex=s.StateIndex<7?9:11;
                            w.Put(w.Get(s.Rep0));continue;
                        }
                    }
                    else
                    {
                        uint distance;
                        if(rc.Bit(ref s.IsRepG1[s.StateIndex])==0)distance=s.Rep1;
                        else
                        {
                            if(rc.Bit(ref s.IsRepG2[s.StateIndex])==0)distance=s.Rep2;
                            else{distance=s.Rep3;s.Rep3=s.Rep2;}
                            s.Rep2=s.Rep1;
                        }
                        s.Rep1=s.Rep0;s.Rep0=distance;
                    }
                    length=(int)Length(rc,s.RepLen,posState)+MatchMinLen;
                    s.StateIndex=s.StateIndex<7?8:11;
                }
                else
                {
                    s.Rep3=s.Rep2;s.Rep2=s.Rep1;s.Rep1=s.Rep0;
                    length=(int)Length(rc,s.Len,posState)+MatchMinLen;
                    s.StateIndex=s.StateIndex<7?7:10;
                    int lenState=length-MatchMinLen;if(lenState>=NumLenToPosStates)lenState=NumLenToPosStates-1;
                    uint slot=Tree(rc,s.PosSlot,(lenState<<6)-1,6);
                    if(slot>=StartPosModelIndex)
                    {
                        int direct=(int)(slot>>1)-1;
                        uint distance=(2|(slot&1))<<direct;
                        if(slot<EndPosModelIndex)distance+=ReverseTree(rc,s.PosSpecial,(int)(distance-slot)-1,direct);
                        else
                        {
                            distance+=rc.DirectBits(direct-NumAlignBits)<<NumAlignBits;
                            distance+=ReverseTree(rc,s.Align,-1,NumAlignBits);
                        }
                        s.Rep0=distance;
                    }
                    else s.Rep0=slot;
                    if(s.Rep0==0xFFFFFFFF)
                    {
                        if(!allowEnd)throw new InvalidDataException("Unexpected LZMA end marker.");
                        return;
                    }
                }
                if(!w.Has(s.Rep0))throw new InvalidDataException("Invalid LZMA distance.");
                if(w.Total+length>end)throw new InvalidDataException("The LZMA data overruns its size.");
                w.Copy(s.Rep0,length);
            }
        }

        internal static void Decode(Stream input,Stream output,byte[] properties,long size)
        {
            if(properties.Length<5)throw new InvalidDataException("Invalid LZMA properties.");
            int d=properties[0];if(d>=9*5*5)throw new InvalidDataException("Invalid LZMA properties.");
            uint dictionary=BitConverter.ToUInt32(properties,1);
            var s=new State();s.Properties(d%9,d/9%5,d/45);s.Reset();
            var w=new Window(WindowSize(dictionary,size),output);
            var rc=new RangeDecoder(new BufferedStream(input,1<<16));rc.Init();
            Run(rc,s,w,size,true);
            w.Flush();
        }

        internal static void DecodeLzma2(Stream input,Stream output,byte[] properties,long size)
        {
            if(properties.Length<1||properties[0]>40)throw new InvalidDataException("Invalid LZMA2 properties.");
            uint dictionary=properties[0]==40?0xFFFFFFFF:(2u|((uint)properties[0]&1))<<(properties[0]/2+11);
            var w=new Window(WindowSize(dictionary,size),output);
            var source=new BufferedStream(input,1<<16);
            var s=new State();bool haveProps=false,needReset=true;
            long done=0;
            while(true)
            {
                int control=source.ReadByte();
                if(control<0)throw new InvalidDataException("The LZMA2 data is truncated.");
                if(control==0)break;
                if(control==1||control==2)
                {
                    if(control==1)w.ResetDictionary();
                    int length=((Next(source)<<8)|Next(source))+1;
                    for(int i=0;i<length;i++)w.Put((byte)Next(source));
                    done+=length;continue;
                }
                if(control<0x80)throw new InvalidDataException("Invalid LZMA2 control byte.");
                long unpacked=(((long)control&0x1F)<<16)+(Next(source)<<8)+Next(source)+1;
                int packed=((Next(source)<<8)|Next(source))+1;
                int mode=(control>>5)&3;
                if(mode>=2)
                {
                    int p=Next(source);if(p>=9*5*5)throw new InvalidDataException("Invalid LZMA2 properties.");
                    s.Properties(p%9,p/9%5,p/45);haveProps=true;
                    if(p%9+p/9%5>4)throw new InvalidDataException("Invalid LZMA2 properties.");
                }
                if(!haveProps)throw new InvalidDataException("LZMA2 data without properties.");
                if(mode==3)w.ResetDictionary();
                if(mode>=1)s.Reset();else if(needReset)throw new InvalidDataException("Invalid LZMA2 state.");
                needReset=false;
                var chunk=new byte[packed];int read=0;
                while(read<packed){int r=source.Read(chunk,read,packed-read);if(r<=0)throw new InvalidDataException("The LZMA2 data is truncated.");read+=r;}
                var rc=new RangeDecoder(new MemoryStream(chunk));rc.Init();
                Run(rc,s,w,unpacked,false);
                done+=unpacked;
                if(done>size)throw new InvalidDataException("The LZMA2 data overruns its size.");
            }
            w.Flush();
            if(done!=size)throw new InvalidDataException("The LZMA2 data size is wrong.");
        }
        private static int Next(Stream s){int b=s.ReadByte();if(b<0)throw new InvalidDataException("The LZMA data is truncated.");return b;}
        private static int WindowSize(uint dictionary,long size)
        {
            long window=Math.Min((long)dictionary,Math.Max(size,1));
            if(window>SevenZipArchive.MaxDictionary)throw new InvalidDataException("The LZMA dictionary is too large.");
            return (int)Math.Max(window,4096);
        }
    }
}
