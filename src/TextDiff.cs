using System.Text;

static class TextDiff
{
    internal record Line(char Op,string Value);

    internal static string[] Lines(string text)
    {
        if(text.Length==0) return [];
        var parts=text.Split('\n');
        for(int i=0;i<parts.Length-1;i++) parts[i]+="\n";
        return parts[^1].Length==0 ? parts[..^1] : parts;
    }

    // Patience diff: a longest ordered chain of unique common lines.
    internal static List<(int Left,int Right)> Anchors(string[] a,string[] b)
    {
        static Dictionary<string,int> Unique(string[] values)
        {
            var map=new Dictionary<string,int>();
            for(int i=0;i<values.Length;i++)
                if(!map.TryAdd(values[i],i)) map[values[i]]=-1;
            return map;
        }
        var left=Unique(a);
        var right=Unique(b);
        List<int> tails=[];
        var previous=new int[b.Length];
        for(int i=0;i<a.Length;i++)
        {
            if(left[a[i]]<0 || !right.TryGetValue(a[i],out int j) || j<0) continue;
            int index=~tails.BinarySearch(j);
            previous[j]=index==0?-1:tails[index-1];
            if(index==tails.Count) tails.Add(j);
            else tails[index]=j;
        }
        List<(int,int)> result=[];
        for(int j=tails.Count==0?-1:tails[^1];j>=0;j=previous[j])
            result.Add((left[b[j]],j));
        result.Reverse();
        return result;
    }

    // Bound memory for large rewrites. A replacement remains a valid patch even
    // if computing the shortest edit script exceeds the comparison budget.
    internal static List<Line> Edits(string[] a,string[] b,bool split=true)
    {
        List<Line> lines=[];
        int start=0,x=a.Length,y=b.Length;
        while(start<x && start<y && a[start]==b[start]) lines.Add(new(' ',a[start++]));
        while(x>start && y>start && a[x-1]==b[y-1]) { x--; y--; }
        int n=x-start,m=y-start;
        int i=0,j=0;
        if((long)(n+1)*(m+1)>4_000_000)
        {
            if(split && n>0 && m>0)
            {
                var anchors=Anchors(a[start..x],b[start..y]);
                if(anchors.Count>0)
                {
                    foreach(var (l,r) in anchors)
                    {
                        if(i!=l || j!=r)
                            lines.AddRange(Edits(a[(start+i)..(start+l)],b[(start+j)..(start+r)],false));
                        lines.Add(new(' ',a[start+l]));
                        i=l+1;
                        j=r+1;
                    }
                    lines.AddRange(Edits(a[(start+i)..x],b[(start+j)..y],false));
                    while(x<a.Length) lines.Add(new(' ',a[x++]));
                    return lines;
                }
            }
            // Linear fallback for large gaps without reliable anchors.
            Dictionary<string,Queue<int>> positions=new();
            for(int k=0;k<m;k++)
            {
                if(!positions.TryGetValue(b[start+k],out var queue)) positions[b[start+k]]=queue=new();
                queue.Enqueue(k);
            }
            while(i<n)
            {
                string line=a[start+i++];
                if(positions.TryGetValue(line,out var queue))
                {
                    while(queue.Count>0 && queue.Peek()<j) queue.Dequeue();
                    if(queue.TryDequeue(out int match))
                    {
                        while(j<match) lines.Add(new('+',b[start+j++]));
                        lines.Add(new(' ',line));
                        j++;
                        continue;
                    }
                }
                lines.Add(new('-',line));
            }
        }
        else if(n>0 && m>0)
        {
            var lengths=new int[n+1,m+1];
            for(int r=n-1;r>=0;r--)
                for(int c=m-1;c>=0;c--)
                    lengths[r,c]=a[start+r]==b[start+c]?1+lengths[r+1,c+1]:Math.Max(lengths[r+1,c],lengths[r,c+1]);
            while(i<n && j<m)
            {
                if(a[start+i]==b[start+j]) { lines.Add(new(' ',a[start+i++])); j++; }
                else if(lengths[i+1,j]>=lengths[i,j+1]) lines.Add(new('-',a[start+i++]));
                else lines.Add(new('+',b[start+j++]));
            }
        }
        while(i<n) lines.Add(new('-',a[start+i++]));
        while(j<m) lines.Add(new('+',b[start+j++]));
        while(x<a.Length) lines.Add(new(' ',a[x++]));
        return lines;
    }

    internal static string Unified(string file,string item,List<Line> lines,int context)
    {
        var s=new StringBuilder();
        s.Append("--- ").Append(item=="added"?"/dev/null":"a/"+file).Append('\n');
        s.Append("+++ ").Append(item=="deleted"?"/dev/null":"b/"+file).Append('\n');
        int left=0,right=0;
        for(int i=0;i<lines.Count;)
        {
            int edit=i;
            while(edit<lines.Count && lines[edit].Op==' ') edit++;
            if(edit==lines.Count) break;
            int start=Math.Max(i,edit-context),last=edit;
            for(int k=edit+1;k<lines.Count && k<=last+2*context+1;k++)
                if(lines[k].Op!=' ') last=k;
            int end=Math.Min(lines.Count,last+context+1);
            left+=start-i; right+=start-i;
            int l=left,r=right;
            for(i=start;i<end;i++) {
                if(lines[i].Op!='+') left++;
                if(lines[i].Op!='-') right++;
            }
            s.Append($"@@ -{l+(left==l?0:1)},{left-l} +{r+(right==r?0:1)},{right-r} @@\n");
            for(int k=start;k<end;k++)
            {
                s.Append(lines[k].Op).Append(lines[k].Value);
                if(!lines[k].Value.EndsWith('\n')) s.Append("\n\\ No newline at end of file\n");
            }
        }
        return s.ToString();
    }
}
