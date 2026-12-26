/*
 * Original author: Daniel Broudy <daniel.broudy .at. gmail.com>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2012 University of Washington - Seattle, WA
 * 
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *     http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.Util;

namespace pwiz.Skyline.Model.Tools
{
    /// <summary>
    /// Class that persists when ImmediateWindow is Closed so external tools can continue to write to it.
    /// </summary>
    public class TextBoxStreamWriterHelper : TextWriter
    {
        // Assume they wont run more than 32 processes at the same time that output to the immediate window.          
        public const int NUM_PROC = 32;

        private readonly Dictionary<int, int> _pidToSmallInt;
        private readonly BitArrayEx _indexesInUse;
        private List<string> _tempFiles; // List of files to delete on exit

        public TextBoxStreamWriterHelper()
        {
            Text = string.Empty;
            _pidToSmallInt = new Dictionary<int, int>();
            _indexesInUse = new BitArrayEx(NUM_PROC);
            _tempFiles = new List<string>();
        }

        public string Text { get; set; }

        public void AddFileForDeleteOnExit(string filename)
        {
            if (!string.IsNullOrEmpty(filename))
            {
                _tempFiles.Add(filename);
            }
        }

        public void WriteLineWithIdentifier(int process, string s)
        {
            int mapping = GetMapping(process);
            if (mapping == -1)
            {
                WriteLine(s);
            }
            else
            {
                WriteLine(mapping + @">" + s);
            }
        }

        private int GetMapping(int pid)
        {
            lock (this)
            {
                int index;
                if (_pidToSmallInt.TryGetValue(pid, out index))
                {
                    return index;
                }
                // If this is the only process, assign -1, which means not to print an identifier
                if (_pidToSmallInt.Count == 0)
                {
                    _pidToSmallInt.Add(pid, -1);
                    return -1;
                }
                // If there is only one, then its identifier may be -1, and need to be changed
                // to start identifying its output
                if (_pidToSmallInt.Count == 1)
                {
                    var pidIndex = _pidToSmallInt.First();
                    if (pidIndex.Value == -1)
                    {
                        _pidToSmallInt.Remove(pidIndex.Key);
                        _pidToSmallInt.Add(pidIndex.Key, _indexesInUse.GetLowest());
                    }
                }
                index = _indexesInUse.GetLowest();
                _pidToSmallInt.Add(pid, index);
                return index;
            }
        }

        public void HandleProcessExit(int pid)
        {
            lock (this)
            {
                int index;
                if (_pidToSmallInt.TryGetValue(pid, out index))
                {
                    _pidToSmallInt.Remove(pid);
                    if (_indexesInUse.IndexInRange(index) && _indexesInUse.Get(index))
                        _indexesInUse.Set(index, false);
                }
            }
        }
        
        protected virtual void OnWroteLine(string args)
        {
            WriteLineEvent handler = Wrote;
            if (handler != null) handler(this, args);
        }
        
        public event WriteLineEvent Wrote;
        
        public override void WriteLine()
        {
            try
            {
                base.WriteLine();
                Text += Environment.NewLine;
            }
// ReSharper disable once EmptyGeneralCatchClause
            catch
            {
            }
            OnWroteLine(string.Empty);
        }
        
        public override void WriteLine(string value)
        {
            try
            {
                base.WriteLine(value);
                Text += value + Environment.NewLine;
            }
// ReSharper disable once EmptyGeneralCatchClause
            catch
            {
            }
            OnWroteLine(value);
        }
        
        public override Encoding Encoding
        {
            get { return Encoding.UTF8; }
        }

        public void Clear()
        {
            Text = string.Empty;
        }

        public void DeleteTempFiles()
        {
            foreach (var tempFile in _tempFiles)
            {
                FileEx.SafeDelete(tempFile, true); // Don't throw if file can't be deleted
                DirectoryEx.SafeDelete(tempFile); // In case that was actually a directory name 
            }
            _tempFiles.Clear();
        }
    }
    
    public delegate void WriteLineEvent(object sender, string args);

    public class BitArrayEx
    {
        public BitArrayEx(int count)
        {
            _bitArray = new BitArray(count, false);
            _length = count;
        }
        private readonly int _length;
        private readonly BitArray _bitArray;

        public int GetLowest()
        {
            for (int i = 0; i < _length; i ++)
            {
                if (!_bitArray.Get(i))
                {
                    _bitArray.Set(i,true);
                    return i;
                }                
            }
            return -1;
        }

        public void Set(int i, bool value)
        {
            _bitArray.Set(i,value);
        }
        
        public bool Get(int i)
        {
            return _bitArray.Get(i);
        }

        public bool IndexInRange(int index)
        {
            return index >= 0 && index < _length;
        }
    }
}
